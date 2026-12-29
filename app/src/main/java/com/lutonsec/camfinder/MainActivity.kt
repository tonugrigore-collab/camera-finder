package com.lutonsec.camfinder

import android.app.AlertDialog
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.*
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.FileProvider
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class MainActivity : AppCompatActivity() {

    private lateinit var nicSpinner: Spinner
    private lateinit var userField: EditText
    private lateinit var passField: EditText
    private lateinit var arpCheck: CheckBox
    private lateinit var findButton: Button
    private lateinit var statusLabel: TextView
    private lateinit var progress: ProgressBar
    private lateinit var deviceList: ListView
    private lateinit var loginState: TextView
    private lateinit var licenseBar: TextView
    private var settingPass = false
    private var project: Project? = null
    private var demo = false     // store screenshots: sample cameras, no network

    private val devices = LinkedHashMap<String, Device>()
    private val ordered = ArrayList<Device>()
    private val localIps = HashSet<String>()
    private lateinit var adapter: DeviceAdapter
    private val lock = Any()

    private var multicastLock: WifiManager.MulticastLock? = null
    private val tempIps = ArrayList<Triple<String, String, Int>>()   // iface, ip, prefix
    @Volatile private var scanning = false

    // Export: the last report written, and "Save to…" pickers (CSV / HTML).
    private lateinit var exportButton: Button
    private var pendingReport: java.io.File? = null
    private val saveCsv = registerForActivityResult(ActivityResultContracts.CreateDocument("text/csv")) { uri -> copyReportTo(uri) }
    private val saveHtml = registerForActivityResult(ActivityResultContracts.CreateDocument("text/html")) { uri -> copyReportTo(uri) }
    private val savePdf = registerForActivityResult(ActivityResultContracts.CreateDocument("application/pdf")) { uri -> copyReportTo(uri) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        intent?.getStringExtra("lang")?.let { L.choose(this, it) }
        L.init(this)
        DeviceTypes.init(this)
        setContentView(R.layout.activity_main)
        L.apply(findViewById(android.R.id.content))
        title = "TotalCamFinder  v" + BuildConfig.VERSION_NAME
        nicSpinner = findViewById(R.id.nicSpinner)
        userField = findViewById(R.id.userField)
        passField = findViewById(R.id.passField)
        arpCheck = findViewById(R.id.arpCheck)
        findButton = findViewById(R.id.findButton)
        statusLabel = findViewById(R.id.statusLabel)
        progress = findViewById(R.id.progress)
        deviceList = findViewById(R.id.deviceList)

        adapter = DeviceAdapter()
        deviceList.adapter = adapter
        deviceList.setOnItemClickListener { _, _, pos, _ -> showActions(ordered[pos]) }
        findButton.setOnClickListener { startScan() }
        exportButton = findViewById(R.id.exportButton)
        exportButton.setOnClickListener { if (gate()) showExport() }
        findViewById<Button>(R.id.projectButton).setOnClickListener { if (gate()) showProject() }

        // Android 15+ draws behind the system bars: keep the list and buttons clear of them.
        val root = findViewById<View>(R.id.root)
        androidx.core.view.ViewCompat.setOnApplyWindowInsetsListener(root) { v, ins ->
            val b = ins.getInsets(androidx.core.view.WindowInsetsCompat.Type.systemBars() or androidx.core.view.WindowInsetsCompat.Type.ime())
            v.setPadding(dp(8) + b.left, dp(8), dp(8) + b.right, dp(8) + b.bottom); ins
        }

        // ---- login: Login button, saved logins (user names only), last one used stays logged in ----
        loginState = findViewById(R.id.loginState)
        findViewById<Button>(R.id.loginButton).setOnClickListener { login() }
        findViewById<Button>(R.id.savedButton).setOnClickListener { pickSavedLogin() }
        passField.setOnEditorActionListener { _, _, _ -> login(); true }
        passField.addTextChangedListener(object : android.text.TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun afterTextChanged(s: android.text.Editable?) {
                if (settingPass) return
                loginState.text = L.t("Press Login to use and save this password"); loginState.setTextColor(Color.rgb(214, 120, 0))
            }
        })
        Logins.last(this)?.let { l -> userField.setText(l.user); setPass(l.password); showLoggedIn(l.user, false) }

        // ---- trial / full version ----
        licenseBar = findViewById(R.id.licenseBar)
        licenseBar.setOnClickListener { showBuy(null) }
        License.onChange = { runOnUiThread { updateLicenseBar() } }
        License.init(this)
        updateLicenseBar()
        if (intent?.getBooleanExtra("demo", false) == true) root.postDelayed({ runDemo() }, 600)

        Thread { Oui.ensureLoaded(applicationContext) }.start()
        populateNics()

        try {
            val wifi = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            multicastLock = wifi.createMulticastLock("camfinder").apply { setReferenceCounted(true); acquire() }
        } catch (_: Exception) {}
    }

    override fun onDestroy() {
        super.onDestroy()
        clearTempIps()
        try { multicastLock?.release() } catch (_: Exception) {}
    }

    private fun populateNics() {
        val nics = NetUtil.localNics()
        nicSpinner.adapter = ArrayAdapter(this, android.R.layout.simple_spinner_dropdown_item, nics)
        if (nics.isEmpty()) setStatus(L.t("No active network adapter found — connect the tester to the switch."))
    }

    private fun selectedNic(): LocalNic? = nicSpinner.selectedItem as? LocalNic
    private fun u() = userField.text.toString().trim()
    private fun p() = passField.text.toString()

    private fun setStatus(s: String) = runOnUiThread { statusLabel.text = s }

    // ---- scanning ----
    private fun startScan() {
        if (scanning) return
        val nics = (0 until nicSpinner.count).mapNotNull { nicSpinner.getItemAtPosition(it) as? LocalNic }
        if (nics.isEmpty()) { populateNics(); return }
        val sel = selectedNic()
        localIps.clear(); nics.forEach { it.ip.hostAddress?.let { ip -> localIps.add(ip) } }
        clearTempIps()
        synchronized(lock) { devices.clear(); ordered.clear() }
        runOnUiThread { adapter.notifyDataSetChanged(); progress.visibility = View.VISIBLE; findButton.isEnabled = false }
        scanning = true
        setStatus(L.t("Scanning…"))
        val scanUser = u(); val scanPass = p()          // for the model / serial lookup
        val deep = arpCheck.isChecked

        Thread {
            try {
                Discovery.scanAll(nics, 5, { upsert(it) }, { })
                if (deep) { setStatus(L.t("ARP sweep across all subnets…")); for (nic in nics) deepSweep(nic) }
                resolveMissingMacs()
                setStatus(L.t("Identifying devices…"))
                fingerprintPass()
                if (scanPass.isNotEmpty()) { setStatus(L.t("Reading model / serial / heads…")); detailsPass(scanUser, scanPass, null) }
            } catch (_: Exception) {
            } finally {
                scanning = false
                val n = synchronized(lock) { devices.size }
                runOnUiThread { progress.visibility = View.GONE; findButton.isEnabled = true }
                setStatus(L.t("Done. {0} device(s) found.", n))
            }
        }.start()
    }

    private fun upsert(d: Device) {
        if (d.ip.isEmpty()) return
        if (d.ip.contains(':')) return           // IPv6 link-local answers (often this phone itself) — the list is IPv4
        if (localIps.contains(d.ip)) return      // skip this device (the tester) itself
        synchronized(lock) {
            val existing = devices[d.key]
            if (existing != null) existing.mergeFrom(d)
            else { devices[d.key] = d; ordered.add(d) }
            (devices[d.key] ?: d).fillVendorFromMac()
        }
        runOnUiThread { adapter.notifyDataSetChanged() }
    }

    /** Provoke ARP across the subnet, then read the ARP table to catch silent devices + fill MACs. */
    private fun deepSweep(nic: LocalNic) {
        val hosts = NetUtil.subnetHosts(nic.ipInt, nic.prefix)
        val pool = Executors.newFixedThreadPool(64)
        // Phones without root can't read the ARP table, so also keep every address that answered a ping or a port.
        val answered = java.util.Collections.synchronizedSet(HashSet<String>())
        for (h in hosts) pool.submit {
            try { if (InetAddress.getByName(h).isReachable(250)) answered.add(h) } catch (_: Exception) {}
            if (h !in answered) for (port in intArrayOf(80, 443, 445, 554, 9100, 22, 8080)) {
                try { Socket().use { it.connect(InetSocketAddress(h, port), 150) }; answered.add(h); break } catch (_: Exception) {}
            }
        }
        pool.shutdown(); try { pool.awaitTermination(20, TimeUnit.SECONDS) } catch (_: Exception) {}
        val inArp = HashSet<String>()
        for (line in Root.readArp().lines().drop(1)) {
            val cols = line.trim().split(Regex("\\s+"))
            if (cols.size >= 4) {
                val ip = cols[0]; val mac = cols[3]
                if (mac != "00:00:00:00:00:00" && mac.count { it == ':' } == 5) {
                    val d = Device().apply { this.ip = ip; this.mac = mac.uppercase(); source = "ARP" }
                    inArp.add(ip)
                    upsert(d)
                }
            }
        }
        for (h in synchronized(answered) { answered.toList() }) if (h !in inArp) upsert(Device().apply { ip = h; source = "Ping" })
    }

    /** ONVIF hits carry no MAC; fill it from the ARP table so the vendor shows. */
    private fun resolveMissingMacs() {
        val arp = HashMap<String, String>()
        for (line in Root.readArp().lines().drop(1)) {
            val c = line.trim().split(Regex("\\s+"))
            if (c.size >= 4 && c[3].count { it == ':' } == 5) arp[c[0]] = c[3].uppercase()
        }
        val todo = synchronized(lock) { ordered.filter { it.mac.isEmpty() } }
        for (d in todo) { val mac = arp[d.ip]; if (mac != null) { d.mac = mac; d.fillVendorFromMac() } }
        runOnUiThread { adapter.notifyDataSetChanged() }
    }

    /** Identify each device (camera / printer / switch / PC / NAS) by port + SNMP fingerprinting, in parallel. */
    private fun fingerprintPass() {
        val all = synchronized(lock) { ArrayList(ordered) }
        val pool = Executors.newFixedThreadPool(16)
        for (d in all) pool.submit {
            try { val r = Fingerprint.probe(d.ip); Fingerprint.inferType(d, r) } catch (_: Exception) {}
            runOnUiThread { adapter.notifyDataSetChanged() }
        }
        pool.shutdown()
        try { pool.awaitTermination(60, TimeUnit.SECONDS) } catch (_: Exception) {}
    }

    // Password lookup: model, serial, number of heads and per-head picture addresses (Details.fill).
    // Only camera-like devices are asked; a rejected password is never retried (account lock-out safety).
    // Call from a background thread. Pass a list to limit it, or null for every camera found.
    private fun detailsPass(user: String, pass: String, only: List<Device>?) {
        val all = (only ?: synchronized(lock) { ordered.toList() }).filter { Details.looksLikeCamera(it) }
        if (all.isEmpty()) return
        val pool = Executors.newFixedThreadPool(6)
        for (d in all) pool.execute {
            try { Details.fill(d, user, pass) } catch (_: Exception) {}
            runOnUiThread { adapter.notifyDataSetChanged() }
        }
        pool.shutdown()
        try { pool.awaitTermination(3, TimeUnit.MINUTES) } catch (_: Exception) {}
        val rejected = all.count { it.authFailedCreds == Details.creds(user, pass) }
        if (rejected > 0) toast(L.t("Password rejected by {0} camera(s) — not retried, to avoid locking the account.", rejected))
    }

    private fun runDemo() {
        demo = true
        licenseBar.visibility = View.GONE
        nicSpinner.adapter = ArrayAdapter(this, android.R.layout.simple_spinner_dropdown_item, listOf("eth0  [192.168.1.50/24]"))
        userField.setText("admin"); setPass("demo-pass"); showLoggedIn("admin", false)
        fun d(ip: String, mac: String, brand: String, vendor: String, model: String, serial: String, heads: Int, type: String = "Camera") =
            Device().apply { this.ip = ip; this.mac = mac; this.brand = brand; this.vendor = vendor; this.model = model
                             this.serial = serial; this.heads = heads; this.type = type; source = "ONVIF" }
        val list = listOf(
            d("192.168.1.64", "44:19:B6:3A:51:0C", "Hikvision", "Hikvision", "DS-2CD2387G2-LU", "DS-2CD2387G2-LU20231104AAWRK1234", 1),
            d("192.168.1.65", "44:19:B6:3A:52:8F", "Hikvision", "Hikvision", "DS-2CD2347G2-LU", "DS-2CD2347G2-LU20230917AAWRL2345", 1),
            d("192.168.1.90", "AC:CC:8E:A4:10:22", "Axis", "Axis Communications AB", "P3727-PLE", "ACCC8EA41022", 4),
            d("192.168.1.91", "AC:CC:8E:B2:7C:05", "Axis", "Axis Communications AB", "P3248-LVE", "ACCC8EB27C05", 1),
            d("192.168.1.108", "3C:EF:8C:61:0A:7B", "Dahua", "Dahua Technology", "IPC-HDW3849H-AS-PV", "8L0A61PAZ7B2C91", 1),
            d("192.168.1.120", "00:09:18:5D:22:E1", "Hanwha", "Hanwha Vision", "XNV-8081Z", "ZQ5D22E1T00119A", 1),
            d("192.168.1.200", "44:19:B6:11:0F:42", "Hikvision", "Hikvision", "DS-7616NXI-K2", "DS-7616NXI-K21620231201CCRR98", 16, "NVR"))
        synchronized(lock) { for (x in list) { devices[x.key] = x; ordered.add(x) } }
        adapter.notifyDataSetChanged()
        setStatus(L.t("Done. {0} device(s) found.", list.size))
        when (intent?.getStringExtra("shot")) {
            "actions" -> showActions(list[2])
            "export" -> showExport()
        }
    }

    private fun isReachable(d: Device): Boolean {
        if (demo) return true
        for (i in 0 until nicSpinner.count) {
            val nic = nicSpinner.getItemAtPosition(i) as? LocalNic ?: continue
            if (NetUtil.sameSubnet(nic, d.ip)) return true
        }
        return false
    }

    // ---- actions ----
    private fun showActions(d: Device) {
        // camera actions only for cameras, recorders, intercoms and access devices; other devices get browser + copy IP
        val all = listOf(0 to L.t("Live view"), 1 to L.t("Open in browser"), 2 to L.t("Change IP / settings"), 3 to L.t("Reset help"),
            4 to L.t("Factory reset"), 5 to L.t("Reboot"), 6 to L.t("Copy IP"))
        val shown = if (Details.looksLikeCamera(d)) all else all.filter { it.first == 1 || it.first == 6 }
        val items = shown.map { it.second }.toTypedArray()
        AlertDialog.Builder(this)
            .setTitle("${d.ip}   ${d.name.ifEmpty { if (d.brand.isNotEmpty()) d.brand else d.vendor }}")
            .setItems(items) { _, idx ->
                when (shown[idx].first) {
                    0 -> if (gate()) liveView(d)
                    1 -> openInBrowser(d)
                    2 -> if (gate()) changeIp(d)
                    3 -> resetHelp(d)
                    4 -> if (gate()) factoryReset(d)
                    5 -> if (gate()) reboot(d)
                    6 -> { (getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                        .setPrimaryClip(android.content.ClipData.newPlainText("ip", d.ip)); setStatus(L.t("Copied {0}", d.ip)) }
                }
            }.show()
    }

    private fun liveView(d: Device) {
        if (!isReachable(d)) {       // off-subnet: borrow a temp IP (root) so the player can reach it, like Open in browser
            val sel = selectedNic()
            val prefix = if (d.mask.isNotEmpty()) NetUtil.prefixFromMask(d.mask) else 24
            val temp = pickTemp(d.ip, prefix)
            if (sel != null && Root.hasSu() && Root.addTempIp(sel.name, temp, prefix)) {
                tempIps.add(Triple(sel.name, temp, prefix))
                setStatus(L.t("Added temp IP {0} to reach {1}", temp, d.ip))
            } else if (!Root.hasSu()) { offSubnetHelp(d, temp, prefix); return }
        }
        val i = Intent(this, LiveActivity::class.java)
        i.putExtra("ip", d.ip); i.putExtra("brand", d.brand); i.putExtra("user", u()); i.putExtra("pass", p())
        startActivity(i)
    }

    private fun webUrl(ip: String, port: Int) =
        (if (port == 443) "https://" else "http://") + ip + (if (port == 80 || port == 443) "" else ":$port") + "/"

    /** Opens the camera's web page on the port that actually answers: the reported web port first, then 80, 443, 8080, 8443. */
    private fun openWhereItAnswers(d: Device) {
        setStatus(L.t("Opening {0}…", d.ip))
        Thread {
            val first = if (d.httpPort > 0) d.httpPort else 80
            val tries = linkedSetOf(first, 80, 443, 8080, 8443)
            val ok = if (demo) first else tries.firstOrNull { port ->
                try { java.net.Socket().use { it.connect(java.net.InetSocketAddress(d.ip, port), 1200); true } } catch (_: Exception) { false }
            }
            runOnUiThread {
                if (ok != null) {
                    if (ok != d.httpPort) { d.httpPort = ok; adapter.notifyDataSetChanged() }
                    setStatus(L.t("{0} web page on port {1}", d.ip, ok)); launch(webUrl(d.ip, ok))
                } else {
                    toast(L.t("{0} didn't answer on web ports {1}. Opening port {2} anyway.", d.ip, tries.joinToString(", "), first))
                    launch(webUrl(d.ip, first))
                }
            }
        }.start()
    }

    private fun openInBrowser(d: Device) {
        val url = webUrl(d.ip, if (d.httpPort > 0) d.httpPort else 80)
        if (isReachable(d)) { openWhereItAnswers(d); return }
        val sel = selectedNic() ?: run { toast(L.t("Pick the adapter on the camera switch first.")); return }
        val prefix = if (d.mask.isNotEmpty()) NetUtil.prefixFromMask(d.mask) else 24
        val temp = pickTemp(d.ip, prefix)
        if (!Root.hasSu()) { offSubnetHelp(d, temp, prefix); return }
        if (Root.addTempIp(sel.name, temp, prefix)) {
            tempIps.add(Triple(sel.name, temp, prefix))
            setStatus(L.t("Added temp IP {0} on {1} to reach {2}", temp, sel.name, d.ip))
            launch(url)
            toast(L.t("Temp IP {0} added so you can reach {1}. It clears on next Find or when you close the app.", temp, d.ip))
        } else toast(L.t("Could not add a temporary IP (root refused)."))
    }

    private fun changeIp(d: Device) {
        val pad = dp(16)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(pad, pad, pad, 0) }
        val ip = EditText(this).apply { hint = L.t("New IP"); setText(d.ip); inputType = InputType.TYPE_CLASS_TEXT }
        val mask = EditText(this).apply { hint = L.t("Subnet mask"); setText(if (d.mask.isNotEmpty()) d.mask else "255.255.255.0") }
        val gw = EditText(this).apply { hint = L.t("Gateway"); setText(d.gateway) }
        box.addView(ip); box.addView(mask); box.addView(gw)
        AlertDialog.Builder(this)
            .setTitle(L.t("Change IP — {0}", d.ip))
            .setView(box)
            .setPositiveButton(L.t("Apply")) { _, _ ->
                runWithReach(d, L.t("Change IP")) {
                    IpChange.setIp(d, u(), p(), ip.text.toString().trim(), mask.text.toString().trim(), gw.text.toString().trim())
                }
            }
            .setNegativeButton(L.t("Cancel"), null).show()
    }

    private fun factoryReset(d: Device) {
        val full = CheckBox(this).apply { text = L.t("Full reset — also wipes network + admin password"); val pd = dp(16); setPadding(pd, pd, pd, 0) }
        AlertDialog.Builder(this)
            .setTitle(L.t("Factory reset — {0}", d.ip))
            .setMessage(L.t("Resets the camera to factory defaults. Needs the admin login."))
            .setView(full)
            .setPositiveButton(L.t("Reset")) { _, _ ->
                runWithReach(d, L.t("Factory reset")) {
                    if (d.brand == "Hikvision") { val r = Hik.factoryReset(d, u(), p(), full.isChecked); if (r.ok) r else Onvif.factoryReset(d, u(), p(), full.isChecked) }
                    else Onvif.factoryReset(d, u(), p(), full.isChecked)
                }
            }
            .setNegativeButton(L.t("Cancel"), null).show()
    }

    private fun reboot(d: Device) {
        AlertDialog.Builder(this).setTitle(L.t("Reboot {0}?", d.ip))
            .setPositiveButton(L.t("Reboot")) { _, _ ->
                runWithReach(d, L.t("Reboot")) {
                    if (d.brand == "Hikvision") { val r = Hik.reboot(d, u(), p()); if (r.ok) r else Onvif.reboot(d, u(), p()) }
                    else Onvif.reboot(d, u(), p())
                }
            }.setNegativeButton(L.t("Cancel"), null).show()
    }

    private fun resetHelp(d: Device) {
        val tv = TextView(this).apply {
            text = buildResetText(d); typeface = android.graphics.Typeface.MONOSPACE; textSize = 12f
            val pd = dp(14); setPadding(pd, pd, pd, pd); setTextIsSelectable(true)
        }
        val scroll = ScrollView(this).apply { addView(tv) }
        AlertDialog.Builder(this).setTitle(L.t("Reset help — {0}", d.ip)).setView(scroll)
            .setPositiveButton(L.t("Close"), null)
            .setNeutralButton(L.t("Copy serial/MAC/date")) { _, _ ->
                (getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                    .setPrimaryClip(android.content.ClipData.newPlainText("info",
                        "IP: ${d.ip}\nMAC: ${d.mac}\nModel: ${d.model}\nSerial: ${d.serial}\nDate: ${today()}"))
            }.show()
    }

    /** Ensure reachability (temp IP if off-subnet + root), run op off the UI thread, show the result. */
    private fun runWithReach(d: Device, title: String, op: () -> OpResult) {
        if (u().isEmpty()) { toast(L.t("Enter the camera's admin user + password first.")); return }
        val sel = selectedNic()
        setStatus(L.t("{0} on {1}…", title, d.ip))
        Thread {
            var temp: Triple<String, String, Int>? = null
            try {
                if (!isReachable(d) && sel != null && Root.hasSu()) {
                    val prefix = if (d.mask.isNotEmpty()) NetUtil.prefixFromMask(d.mask) else 24
                    val t = pickTemp(d.ip, prefix)
                    if (Root.addTempIp(sel.name, t, prefix)) temp = Triple(sel.name, t, prefix)
                }
                val r = op()
                runOnUiThread {
                    AlertDialog.Builder(this).setTitle(if (r.ok) "$title — done" else "$title — failed")
                        .setMessage(r.message).setPositiveButton(L.t("OK"), null).show()
                }
                setStatus("$title: ${if (r.ok) "done" else "failed"}")
            } catch (e: Exception) { setStatus("$title error: ${e.message}") }
            finally { if (temp != null) Root.delTempIp(temp.first, temp.second, temp.third) }
        }.start()
    }

    private fun buildResetText(d: Device): String {
        val brand = if (d.brand.isEmpty()) "(unknown — check the label)" else d.brand
        val sb = StringBuilder()
        sb.append(L.t("Reset this camera — the physical button, and the no-password routes.\n"))
        sb.append(L.t("No password cracking; these are the manufacturer-supported ways.\n"))
        sb.append("=".repeat(58)).append('\n')
        sb.append(L.t("This device:\n"))
        sb.append(L.t("   IP     : {0}\n   MAC    : {1}\n   Vendor : {2}\n", d.ip, d.mac, d.vendor))
        sb.append(L.t("   Brand  : {0}\n   Model  : {1}\n   Serial : {2}\n", brand, d.model, d.serial))
        sb.append(L.t("   Today  : {0}   (manufacturer reset codes are tied to this date)\n", today()))
        sb.append("=".repeat(58)).append("\n\n")
        sb.append(ResetGuide.physicalBlock(brand, d.model)).append('\n')
        sb.append(L.t("(Matched to the brand/series. The exact button spot is on the\n model's own label — the form factor decides where it hides.)\n\n"))
        sb.append("-".repeat(58)).append('\n')
        sb.append(L.t("LOCKED OUT (no button, or it won't default) — manufacturer reset:\n"))
        when {
            brand == "Hikvision" -> {
                sb.append(L.t("  - Newer firmware: SADP -> 'Forgot Password' -> Export the file,\n"))
                sb.append(L.t("    send it to your Hik dealer/support the SAME day.\n"))
                sb.append(L.t("  - Older firmware: give them the Serial + today's date above.\n"))
                sb.append(L.t("  - They return a reset code valid for that date; enter it in SADP.\n"))
            }
            brand == "Dahua" || brand == "Honeywell" || brand == "Amcrest" || brand == "Lorex" -> {
                sb.append(L.t("  - Reset email / security questions set at activation: 'Forgot\n"))
                sb.append(L.t("    password' on the login page -> temporary code -> new password.\n"))
                sb.append(L.t("  - Otherwise give Dahua support the Serial + today's date for a\n"))
                sb.append(L.t("    temporary password (ConfigTool shows the same serial).\n"))
            }
            else -> {
                sb.append(L.t("  - Most brands reset a forgotten password from the serial + date,\n"))
                sb.append(L.t("    or a reset email set at setup. Give support Serial+MAC+date.\n"))
                sb.append(L.t("  - ONVIF cameras: the physical button above is the sure route.\n"))
            }
        }
        return sb.toString()
    }

    // ---- export report ----
    private fun showExport() {
        if (scanning) { toast(L.t("Wait for the scan to finish, then Export.")); return }
        val all = synchronized(lock) { ordered.toList() }.sortedBy { Report.ipSortKey(it.ip) }
        if (all.isEmpty()) { toast(L.t("Nothing to export yet — run Find first.")); return }

        val pad = dp(16)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(pad, dp(8), pad, 0) }
        fun header(t: String) = TextView(this).apply {
            text = t; textSize = 15f; setTypeface(typeface, android.graphics.Typeface.BOLD); setPadding(0, dp(12), 0, dp(2))
        }

        box.addView(header(L.t("Columns")))
        val colBoxes = Report.COLS.mapIndexed { i, c ->
            CheckBox(this).apply { text = L.t(if (c == Report.SNAP) c else c); isChecked = Report.colChecked[i] }.also { box.addView(it) }
        }

        box.addView(header(L.t("Devices")))
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        val allBtn = Button(this).apply { text = L.t("All") }
        val noneBtn = Button(this).apply { text = L.t("None") }
        row.addView(allBtn); row.addView(noneBtn); box.addView(row)
        val devBoxes = all.map { d ->
            val b = if (d.brand.isNotEmpty()) d.brand else d.vendor
            CheckBox(this).apply {
                text = (d.ip + "   " + b + (if (d.model.isNotEmpty()) " " + d.model else "")).trim(); isChecked = true
            }.also { box.addView(it) }
        }
        allBtn.setOnClickListener { devBoxes.forEach { it.isChecked = true } }
        noneBtn.setOnClickListener { devBoxes.forEach { it.isChecked = false } }

        box.addView(header(L.t("Format")))
        val rg = RadioGroup(this)
        val fmtButtons = listOf(L.t("PDF report"), L.t("CSV (opens in Excel)"), L.t("HTML page (web browser)")).map {
            RadioButton(this).apply { text = it; id = View.generateViewId() }.also { b -> rg.addView(b) }
        }
        rg.check(fmtButtons[Report.lastFormat.coerceIn(0, 2)].id)
        box.addView(rg)
        box.addView(TextView(this).apply {
            text = L.t("Model / serial / snapshots use the User / Password above."); textSize = 12f; setPadding(0, dp(6), 0, dp(6))
        })

        AlertDialog.Builder(this)
            .setTitle(L.t("Export report"))
            .setView(ScrollView(this).apply { addView(box) })
            .setNegativeButton(L.t("Cancel"), null)
            .setPositiveButton(L.t("Export")) { _, _ ->
                for (i in colBoxes.indices) Report.colChecked[i] = colBoxes[i].isChecked
                val fmt = fmtButtons.indexOfFirst { it.id == rg.checkedRadioButtonId }.coerceAtLeast(0)
                Report.lastFormat = fmt
                val cols = Report.COLS.filterIndexed { i, _ -> colBoxes[i].isChecked }.toMutableList()
                val snap = fmt != 1 && cols.contains(Report.SNAP)
                if (fmt == 1) cols.remove(Report.SNAP)                    // a CSV is text only — no pictures
                val devs = all.filterIndexed { i, _ -> devBoxes[i].isChecked }
                when {
                    cols.isEmpty() -> toast(L.t("Pick at least one column."))
                    devs.isEmpty() -> toast(L.t("Pick at least one device."))
                    else -> runExport(cols, devs, fmt, snap)
                }
            }.show()
    }

    private fun runExport(cols: List<String>, devs: List<Device>, fmt: Int, snap: Boolean) {
        val user = u(); val pass = p()
        val sel = selectedNic()
        val cams = devs.filter { Details.looksLikeCamera(it) }
        val lookup = pass.isNotEmpty() && cams.isNotEmpty()
        val offNet = if (snap || lookup) cams.filter { !isReachable(it) } else emptyList()
        exportButton.isEnabled = false
        progress.visibility = View.VISIBLE
        setStatus(when { lookup -> L.t("Reading model / serial / heads…"); snap -> L.t("Grabbing pictures…"); else -> L.t("Writing report…") })
        Thread {
            val snaps = java.util.concurrent.ConcurrentHashMap<String, List<String?>>()
            // Off-subnet cameras: borrow a temp IP for their range (root only), same as Open in browser.
            if (sel != null && offNet.isNotEmpty() && Root.hasSu()) {
                for (d in offNet) {
                    val prefix = if (d.mask.isNotEmpty()) NetUtil.prefixFromMask(d.mask) else 24
                    val temp = pickTemp(d.ip, prefix)
                    val have = synchronized(tempIps) { tempIps.any { it.second == temp } }
                    if (!have && Root.addTempIp(sel.name, temp, prefix)) synchronized(tempIps) { tempIps.add(Triple(sel.name, temp, prefix)) }
                }
            }
            if (lookup) detailsPass(user, pass, cams)
            if (snap) {
                setStatus(L.t("Grabbing pictures 0/{0}…", cams.size))
                val done = java.util.concurrent.atomic.AtomicInteger()
                val pool = Executors.newFixedThreadPool(4)
                for (d in cams) pool.execute {
                    try { Report.grabThumbs(d, user, pass).let { if (it.isNotEmpty()) snaps[d.key] = it } } catch (_: Exception) {}
                    setStatus(L.t("Grabbing pictures {0}/{1}…", done.incrementAndGet(), cams.size))
                }
                pool.shutdown()
                try { pool.awaitTermination(5, TimeUnit.MINUTES) } catch (_: Exception) {}
            }
            val file = try {
                val dir = java.io.File(cacheDir, "reports").apply { mkdirs() }
                val f = java.io.File(dir, Report.fileName(fmt))
                when (fmt) {
                    0 -> java.io.FileOutputStream(f).use { Report.writePdf(cols, devs, snaps, it) }
                    1 -> f.writeBytes(byteArrayOf(0xEF.toByte(), 0xBB.toByte(), 0xBF.toByte()) +   // BOM so Excel reads UTF-8
                                      Report.csv(cols, devs).toByteArray(Charsets.UTF_8))
                    else -> f.writeText(Report.html(cols, devs, snaps), Charsets.UTF_8)
                }
                f
            } catch (_: Exception) { null }
            runOnUiThread {
                exportButton.isEnabled = true
                progress.visibility = View.GONE
                adapter.notifyDataSetChanged()
                if (file == null) { setStatus(L.t("Could not write the report.")); return@runOnUiThread }
                setStatus(if (snap) L.t("Report ready — pictures from {0} of {1} cameras.", snaps.size, cams.size) else L.t("Report ready."))
                reportReady(file, fmt)
            }
        }.start()
    }

    private fun reportReady(file: java.io.File, fmt: Int) {
        pendingReport = file
        val uri = FileProvider.getUriForFile(this, "$packageName.files", file)
        val mime = when (fmt) { 0 -> "application/pdf"; 1 -> "text/csv"; else -> "text/html" }
        AlertDialog.Builder(this)
            .setTitle(L.t("Report ready"))
            .setMessage(file.name)
            .setPositiveButton(L.t("Share…")) { _, _ ->
                val i = Intent(Intent.ACTION_SEND).apply {
                    type = mime
                    putExtra(Intent.EXTRA_STREAM, uri)
                    putExtra(Intent.EXTRA_SUBJECT, L.t("TotalCamFinder report"))
                    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                }
                try { startActivity(Intent.createChooser(i, L.t("Share report"))) } catch (e: Exception) { toast(e.message ?: L.t("Share failed")) }
            }
            .setNeutralButton(L.t("Save to…")) { _, _ ->
                when (fmt) { 0 -> savePdf.launch(file.name); 1 -> saveCsv.launch(file.name); else -> saveHtml.launch(file.name) }
            }
            .setNegativeButton(L.t("Open")) { _, _ ->
                val i = Intent(Intent.ACTION_VIEW).apply { setDataAndType(uri, mime); addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION) }
                try { startActivity(i) } catch (_: Exception) {
                    toast(L.t("No app here opens a {0} file — use Share or Save instead.", when (fmt) { 0 -> "PDF"; 1 -> "CSV"; else -> "web page" }))
                }
            }.show()
    }

    private fun copyReportTo(uri: Uri?) {
        val f = pendingReport ?: return
        if (uri == null) return
        try {
            contentResolver.openOutputStream(uri)?.use { out -> f.inputStream().use { it.copyTo(out) } }
            toast(L.t("Saved {0}", f.name))
        } catch (e: Exception) { toast(L.t("Save failed: {0}", e.message)) }
    }

    // ---- login ----
    private fun setPass(p: String) { settingPass = true; try { passField.setText(p) } finally { settingPass = false } }

    private fun showLoggedIn(user: String, lookUp: Boolean) {
        loginState.text = L.t("✓ Logged in as {0}  (saved — tap ▾ to switch or forget)", user)
        loginState.setTextColor(Color.rgb(33, 130, 60))
        if (!lookUp || scanning) return
        val found = synchronized(lock) { ordered.toList() }
        if (found.isEmpty()) return
        val us = u(); val ps = p()
        setStatus(L.t("Logging in to the cameras found…"))
        Thread { detailsPass(us, ps, null); setStatus(L.t("Login used on the cameras found.")) }.start()
    }

    private fun login() {
        val us = u(); val ps = p()
        if (us.isEmpty() || ps.isEmpty()) {
            loginState.text = L.t("Type the user name and password, then press Login"); loginState.setTextColor(Color.rgb(178, 34, 34)); return
        }
        Logins.remember(this, us, ps)
        (getSystemService(Context.INPUT_METHOD_SERVICE) as android.view.inputmethod.InputMethodManager)
            .hideSoftInputFromWindow(passField.windowToken, 0)
        showLoggedIn(us, true)
    }

    private fun pickSavedLogin() {
        val list = Logins.all(this)
        if (list.isEmpty()) { toast(L.t("No saved logins yet — type the user and password, then press Login.")); return }
        val labels = list.map { Logins.label(list, it) }.toTypedArray()
        AlertDialog.Builder(this).setTitle(L.t("Saved logins"))
            .setItems(labels) { _, i ->
                val l = list[i]; userField.setText(l.user); setPass(l.password); Logins.use(this, l); showLoggedIn(l.user, true)
            }
            .setNeutralButton(L.t("Forget one…")) { _, _ ->
                AlertDialog.Builder(this).setTitle(L.t("Forget which login?"))
                    .setItems(labels) { _, i -> Logins.forget(this, list[i]); setPass(""); loginState.text = L.t("Login forgotten — type a password and press Login") }
                    .setNegativeButton(L.t("Cancel"), null).show()
            }
            .setNegativeButton(L.t("Close"), null).show()
    }

    // ---- trial / full version ----
    private fun updateLicenseBar() {
        if (License.isFull(this)) { licenseBar.visibility = View.GONE; return }
        licenseBar.visibility = View.VISIBLE
        licenseBar.text = if (License.trialDaysLeft(this) > 0)
            "Trial — ${License.trialDaysLeft(this)} day(s) left with everything. Tap to buy the full version."
        else "Free version: find cameras, open in browser, reset help. Tap to unlock everything (one-time purchase)."
    }

    /** True when the feature may run; otherwise explains and offers the purchase. */
    private fun gate(): Boolean {
        if (License.allowed(this)) return true
        showBuy(L.t("The free trial has ended."))
        return false
    }

    private fun showBuy(reason: String?) {
        if (License.isFull(this)) { toast(L.t("You have the full version — thank you!")); return }
        val price = License.price()
        val msg = (if (reason != null) "$reason\n\n" else "") +
            "The full version unlocks for good, one-time purchase${if (price.isNotEmpty()) " ($price)" else ""}:\n\n" +
            "• Change IP — every brand\n• Live view of every head\n• Reports (PDF / Excel / web) with pictures\n" +
            "• Projects — scan a site in parts, one report\n• Factory reset and reboot\n\n" +
            "Free forever: find cameras, open them in the browser, reset help."
        AlertDialog.Builder(this).setTitle(L.t("TotalCamFinder full version")).setMessage(msg)
            .setPositiveButton(L.t("Buy")) { _, _ -> if (!License.buy(this)) toast(L.t("Google Play isn't ready — check the internet and try again.")) }
            .setNegativeButton(L.t("Not now"), null).show()
    }

    // ---- projects: scan a site in parts, export one merged report ----
    private fun prefs() = getSharedPreferences("totalcamfinder", Context.MODE_PRIVATE)

    private fun showProject() {
        if (project == null) {
            val last = prefs().getString("lastProject", "") ?: ""
            if (last.isNotEmpty() && java.io.File(last).exists()) try { project = Project.load(java.io.File(last)) } catch (_: Exception) {}
        }
        val pr = project
        if (pr == null) {
            AlertDialog.Builder(this).setTitle(L.t("Projects"))
                .setMessage(L.t("A project keeps several scans of one site (when not every camera can be online at once) and exports them as one report — doubles removed, IP conflicts marked red."))
                .setPositiveButton(L.t("New project")) { _, _ -> newProject() }
                .setNeutralButton(L.t("Open…")) { _, _ -> openProject() }
                .setNegativeButton(L.t("Close"), null).show()
            return
        }
        val merged = pr.merge()
        val pad = dp(16)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(pad, dp(8), pad, 0) }
        fun header(t: String) = TextView(this).apply { text = t; textSize = 15f; setTypeface(typeface, android.graphics.Typeface.BOLD); setPadding(0, dp(10), 0, dp(4)) }
        val conflicts = merged.count { it.conflict }; val moved = merged.count { it.ipChanged }
        box.addView(TextView(this).apply {
            text = L.t("{0} device(s) in {1} part(s)", merged.size, pr.parts.size) +
                (if (conflicts > 0) "  ·  " + L.t("{0} with an IP conflict (red)", conflicts) else "") +
                (if (moved > 0) "  ·  " + L.t("{0} changed IP (yellow)", moved) else "")
        })
        box.addView(header(L.t("Parts  (tap one to remove it)")))
        if (pr.parts.isEmpty()) box.addView(TextView(this).apply { text = L.t("No parts yet — run Find, then tap Add current scan.") })
        var dlg: AlertDialog? = null
        for (part in pr.parts) box.addView(TextView(this).apply {
            text = part.toString(); setPadding(0, dp(6), 0, dp(6))
            setOnClickListener {
                AlertDialog.Builder(this@MainActivity).setTitle(L.t("Remove {0}?", part.label))
                    .setPositiveButton(L.t("Remove")) { _, _ -> pr.parts.remove(part); pr.save(); dlg?.dismiss(); showProject() }
                    .setNegativeButton(L.t("Cancel"), null).show()
            }
        })
        box.addView(header(L.t("All devices")))
        for (m in merged.sortedBy { Report.ipSortKey(it.dev.ip) }) box.addView(TextView(this).apply {
            val d = m.dev
            text = "${d.ip}   ${d.brand.ifEmpty { d.vendor }} ${d.model}".trim() + "\n" +
                listOf(d.mac, if (d.serial.isNotEmpty()) "S/N ${d.serial}" else "", m.parts.joinToString("+"), m.noteText)
                    .filter { it.isNotEmpty() }.joinToString("  ·  ")
            textSize = 13f; setPadding(dp(4), dp(5), dp(4), dp(5))
            setBackgroundColor(when { m.conflict -> Color.rgb(255, 214, 214); m.ipChanged -> Color.rgb(255, 244, 204); else -> Color.TRANSPARENT })
            if (m.conflict || m.ipChanged) setTextColor(Color.BLACK)
        })
        box.addView(LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; setPadding(0, dp(10), 0, 0)
            addView(Button(this@MainActivity).apply { text = L.t("New"); setOnClickListener { dlg?.dismiss(); newProject() } })
            addView(Button(this@MainActivity).apply { text = L.t("Open…"); setOnClickListener { dlg?.dismiss(); openProject() } })
        })
        dlg = AlertDialog.Builder(this).setTitle(L.t("Project: {0}", pr.name))
            .setView(ScrollView(this).apply { addView(box) })
            .setPositiveButton(L.t("Add current scan")) { _, _ -> addScanToProject(pr) }
            .setNeutralButton(L.t("Export one report")) { _, _ -> exportProject(pr) }
            .setNegativeButton(L.t("Close"), null).create()
        dlg.show()
    }

    private fun newProject() {
        val name = EditText(this).apply { hint = L.t("Site name, e.g. Oakville plaza"); val pd = dp(16); setPadding(pd, pd, pd, pd) }
        AlertDialog.Builder(this).setTitle(L.t("New project")).setView(name)
            .setPositiveButton(L.t("Create")) { _, _ ->
                val pr = Project.create(filesDir, name.text.toString())
                project = pr; prefs().edit().putString("lastProject", pr.file.path).apply()
                showProject()
            }.setNegativeButton(L.t("Cancel"), null).show()
    }

    private fun openProject() {
        val files = Project.list(filesDir)
        if (files.isEmpty()) { toast(L.t("No saved projects yet.")); return }
        AlertDialog.Builder(this).setTitle(L.t("Open project"))
            .setItems(files.map { it.nameWithoutExtension }.toTypedArray()) { _, i ->
                try {
                    project = Project.load(files[i]); prefs().edit().putString("lastProject", files[i].path).apply(); showProject()
                } catch (e: Exception) { toast(L.t("Couldn't open it: {0}", e.message)) }
            }.setNegativeButton(L.t("Cancel"), null).show()
    }

    private fun addScanToProject(pr: Project) {
        if (scanning) { toast(L.t("Wait for the scan to finish.")); return }
        val devs = synchronized(lock) { ordered.toList() }
        if (devs.isEmpty()) { toast(L.t("Run Find first, then add the scan to the project.")); return }
        val user = u(); val pass = p()
        progress.visibility = View.VISIBLE
        setStatus(L.t("Adding to the project — reading details and pictures…"))
        Thread {
            val cams = devs.filter { Details.looksLikeCamera(it) && isReachable(it) }
            val snaps = java.util.concurrent.ConcurrentHashMap<String, List<String?>>()
            if (pass.isNotEmpty() && cams.isNotEmpty()) {
                detailsPass(user, pass, cams)
                val pool = Executors.newFixedThreadPool(4)
                for (d in cams) pool.execute { try { Report.grabThumbs(d, user, pass).let { if (it.isNotEmpty()) snaps[d.key] = it } } catch (_: Exception) {} }
                pool.shutdown(); try { pool.awaitTermination(5, TimeUnit.MINUTES) } catch (_: Exception) {}
            }
            val part = ProjectPart(pr.nextPartLabel(),
                java.text.SimpleDateFormat("yyyy-MM-dd HH:mm", java.util.Locale.US).format(java.util.Date()))
            for (d in devs) part.devices.add(ProjectDevice.from(d, snaps[d.key]))
            pr.parts.add(part)
            try { pr.save() } catch (e: Exception) { toast(L.t("Couldn't save the project: {0}", e.message)) }
            runOnUiThread {
                progress.visibility = View.GONE
                setStatus(L.t("{0} added to {1}: {2} device(s).", part.label, pr.name, devs.size))
                showProject()
            }
        }.start()
    }

    private fun exportProject(pr: Project) {
        val merged = pr.merge()
        if (merged.isEmpty()) { toast(L.t("The project has no devices yet.")); return }
        val fmts = arrayOf(L.t("PDF report"), L.t("CSV (opens in Excel)"), L.t("HTML page (web browser)"))
        AlertDialog.Builder(this).setTitle(L.t("Export one report — {0}", pr.name))
            .setSingleChoiceItems(fmts, Report.lastFormat) { d, fmt ->
                d.dismiss(); Report.lastFormat = fmt
                val cols = Report.COLS.filterIndexed { i, _ -> Report.colChecked[i] }.toMutableList()
                if (fmt == 1) cols.remove(Report.SNAP)
                if (merged.any { it.notes.isNotEmpty() }) cols.add(Report.NOTES)
                val devs = merged.map { it.dev }.sortedBy { Report.ipSortKey(it.ip) }
                val snaps = HashMap<String, List<String?>>()
                for (m in merged) m.snapshots?.let { snaps[m.dev.key] = it }
                val ex = ReportExtras(L.t("TotalCamFinder — {0}", pr.name), "${pr.parts.size} part(s)",
                    merged.associate { it.dev.key to it.noteText },
                    merged.filter { it.conflict }.map { it.dev.key }.toSet(),
                    merged.filter { it.ipChanged && !it.conflict }.map { it.dev.key }.toSet())
                Thread {
                    val file = try {
                        val dir = java.io.File(cacheDir, "reports").apply { mkdirs() }
                        val f = java.io.File(dir, pr.name.replace(' ', '-') + "-" + Report.fileName(fmt))
                        when (fmt) {
                            0 -> java.io.FileOutputStream(f).use { Report.writePdf(cols, devs, snaps, it, ex) }
                            1 -> f.writeBytes(byteArrayOf(0xEF.toByte(), 0xBB.toByte(), 0xBF.toByte()) + Report.csv(cols, devs, ex).toByteArray(Charsets.UTF_8))
                            else -> f.writeText(Report.html(cols, devs, snaps, ex), Charsets.UTF_8)
                        }
                        f
                    } catch (_: Exception) { null }
                    runOnUiThread { if (file == null) toast(L.t("Could not write the report.")) else reportReady(file, fmt) }
                }.start()
            }.setNegativeButton(L.t("Cancel"), null).show()
    }

    // ---- helpers ----
    private fun pickTemp(cameraIp: String, prefix: Int): String {
        return try {
            val ipInt = NetUtil.ipToInt(cameraIp); val m = NetUtil.maskFromPrefix(prefix); val net = ipInt and m
            val base = NetUtil.intToIp(net).substringBeforeLast('.')
            for (h in intArrayOf(222, 223, 224, 199, 188, 111, 77, 66)) { val c = "$base.$h"; if (c != cameraIp) return c }
            "$base.250"
        } catch (_: Exception) { "192.168.1.250" }
    }

    /**
     * Camera on another range and no root: Android doesn't let a normal app change the tester's IP, so show
     * exactly what to type and jump straight to the network settings (IP already copied for pasting).
     */
    private fun offSubnetHelp(d: Device, temp: String, prefix: Int) {
        val mask = NetUtil.intToIp(NetUtil.maskFromPrefix(prefix))
        val gw = if (d.ip.startsWith("169.254.")) "(leave empty)" else
            (if (d.gateway.isNotEmpty()) d.gateway else temp.substringBeforeLast('.') + ".1")
        val mine = selectedNic()?.ip?.hostAddress ?: ""
        val typo = if (mine.startsWith("196.168.")) "\n\n⚠ The tester is now $mine — 196 looks like a typo for 192." else ""
        val msg = "Camera ${d.ip} is on a different range than the tester ($mine).\n\n" +
            "Android doesn't allow apps to change the tester's IP (only rooted testers), so set it once by hand:\n\n" +
            "   IP address:   $temp\n   Subnet mask:  $mask  (prefix $prefix)\n   Gateway:      $gw\n\n" +
            "Settings → Ethernet (or Network) → Static IP. The IP is copied — just paste it.\n" +
            "Then come back and tap the camera again." + typo
        AlertDialog.Builder(this).setTitle(L.t("Set the tester's IP"))
            .setMessage(msg)
            .setPositiveButton(L.t("Open network settings")) { _, _ ->
                (getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                    .setPrimaryClip(android.content.ClipData.newPlainText("ip", temp))
                openNetworkSettings()
            }
            .setNegativeButton(L.t("Close"), null)
            .show()
    }

    private fun openNetworkSettings() {
        // Ethernet page if the tester's Android has one, else Network, else main Settings.
        for (a in arrayOf("android.settings.ETHERNET_SETTINGS", android.provider.Settings.ACTION_WIRELESS_SETTINGS,
                          android.provider.Settings.ACTION_SETTINGS)) {
            try { startActivity(Intent(a).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)); return } catch (_: Exception) { }
        }
        toast(L.t("Open the tester's Settings → Ethernet"))
    }

    private fun clearTempIps() { for (t in tempIps) Root.delTempIp(t.first, t.second, t.third); tempIps.clear() }
    private fun launch(url: String) { try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) } catch (e: Exception) { toast(e.message ?: L.t("open failed")) } }
    // Menu: "More apps from us" (the shared list of our other apps).
    override fun onCreateOptionsMenu(menu: android.view.Menu): Boolean {
        menu.add(0, 1, 0, L.t("More apps from us"))
        menu.add(0, 2, 0, L.t("Language"))
        return true
    }

    override fun onOptionsItemSelected(item: android.view.MenuItem): Boolean {
        if (item.itemId == 1) { MoreApps.show(this); return true }
        if (item.itemId == 2) {
            val cur = L.chosen(this)
            val names = L.LANGS.map { if (it.first.isEmpty()) L.t("Automatic (phone language)") else it.second }.toTypedArray()
            AlertDialog.Builder(this).setTitle(L.t("Language"))
                .setSingleChoiceItems(names, L.LANGS.indexOfFirst { it.first == cur }.coerceAtLeast(0)) { dlg, which ->
                    dlg.dismiss(); L.choose(this, L.LANGS[which].first); recreate()
                }.setNegativeButton(L.t("Cancel"), null).show()
            return true
        }
        return super.onOptionsItemSelected(item)
    }

    private fun toast(m: String) = runOnUiThread { Toast.makeText(this, m, Toast.LENGTH_LONG).show() }
    private fun today() = java.text.SimpleDateFormat("yyyy-MM-dd", java.util.Locale.US).format(java.util.Date())
    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()

    // ---- list adapter ----
    inner class DeviceAdapter : BaseAdapter() {
        override fun getCount() = synchronized(lock) { ordered.size }
        override fun getItem(position: Int) = synchronized(lock) { ordered[position] }
        override fun getItemId(position: Int) = position.toLong()
        override fun getView(position: Int, convertView: View?, parent: ViewGroup?): View {
            val view = convertView ?: layoutInflater.inflate(android.R.layout.simple_list_item_2, parent, false)
            val d = getItem(position)
            val t1 = view.findViewById<TextView>(android.R.id.text1)
            val t2 = view.findViewById<TextView>(android.R.id.text2)
            val brand = if (d.brand.isNotEmpty()) d.brand else "?"
            val typeStr = if (d.type.isNotEmpty() && d.type != "?") "  ·  ${L.t(d.type)}" else ""
            t1.text = "${d.ip}    $brand$typeStr"
            val bits = listOfNotNull(d.name.ifEmpty { null }, d.vendor.ifEmpty { null }, d.model.ifEmpty { null },
                if (d.heads > 1) L.t("{0} heads", d.heads) else null,
                if (d.serial.isNotEmpty()) "S/N ${d.serial}" else null,
                d.mac.ifEmpty { null }, L.t("Web {0}", if (d.httpPort > 0) d.httpPort else 80), d.source.ifEmpty { null },
                if (d.authFailedCreds.isNotEmpty() && d.authFailedCreds == d.detailsCreds) "wrong password" else null)
            t2.text = bits.joinToString("  ·  ")
            val reachable = isReachable(d)
            view.setBackgroundColor(when {
                !d.activated -> Color.parseColor("#FFE0E0")
                !reachable -> Color.parseColor("#FFF9D6")
                else -> Color.TRANSPARENT
            })
            return view
        }
    }
}
