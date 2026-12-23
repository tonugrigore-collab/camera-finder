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
        setContentView(R.layout.activity_main)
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
                loginState.text = "Press Login to use and save this password"; loginState.setTextColor(Color.rgb(214, 120, 0))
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
        if (nics.isEmpty()) setStatus("No active network adapter found — connect the tester to the switch.")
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
        setStatus("Scanning…")
        val scanUser = u(); val scanPass = p()          // for the model / serial lookup
        val deep = arpCheck.isChecked

        Thread {
            try {
                Discovery.scanAll(nics, 5, { upsert(it) }, { })
                if (deep) { setStatus("ARP sweep across all subnets…"); for (nic in nics) deepSweep(nic) }
                resolveMissingMacs()
                setStatus("Identifying devices…")
                fingerprintPass()
                if (scanPass.isNotEmpty()) { setStatus("Reading model / serial / heads…"); detailsPass(scanUser, scanPass, null) }
            } catch (_: Exception) {
            } finally {
                scanning = false
                val n = synchronized(lock) { devices.size }
                runOnUiThread { progress.visibility = View.GONE; findButton.isEnabled = true }
                setStatus("Done. $n device(s) found.")
            }
        }.start()
    }

    private fun upsert(d: Device) {
        if (d.ip.isEmpty()) return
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
        for (h in hosts) pool.submit {
            try { InetAddress.getByName(h).isReachable(250) } catch (_: Exception) {}
            try { Socket().use { it.connect(InetSocketAddress(h, 80), 150) } } catch (_: Exception) {}
        }
        pool.shutdown(); try { pool.awaitTermination(8, TimeUnit.SECONDS) } catch (_: Exception) {}
        for (line in Root.readArp().lines().drop(1)) {
            val cols = line.trim().split(Regex("\\s+"))
            if (cols.size >= 4) {
                val ip = cols[0]; val mac = cols[3]
                if (mac != "00:00:00:00:00:00" && mac.count { it == ':' } == 5) {
                    val d = Device().apply { this.ip = ip; this.mac = mac.uppercase(); source = "ARP" }
                    upsert(d)
                }
            }
        }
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
        if (rejected > 0) toast("Password rejected by $rejected camera(s) — not retried, to avoid locking the account.")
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
        setStatus("Done. ${list.size} device(s) found.")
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
        val items = arrayOf("Live view", "Open in browser", "Change IP / settings", "Reset help", "Factory reset", "Reboot", "Copy IP")
        AlertDialog.Builder(this)
            .setTitle("${d.ip}   ${if (d.brand.isNotEmpty()) d.brand else d.vendor}")
            .setItems(items) { _, which ->
                when (which) {
                    0 -> if (gate()) liveView(d)
                    1 -> openInBrowser(d)
                    2 -> if (gate()) changeIp(d)
                    3 -> resetHelp(d)
                    4 -> if (gate()) factoryReset(d)
                    5 -> if (gate()) reboot(d)
                    6 -> { (getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                        .setPrimaryClip(android.content.ClipData.newPlainText("ip", d.ip)); setStatus("Copied ${d.ip}") }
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
                setStatus("Added temp IP $temp to reach ${d.ip}")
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
        setStatus("Opening ${d.ip}…")
        Thread {
            val first = if (d.httpPort > 0) d.httpPort else 80
            val tries = linkedSetOf(first, 80, 443, 8080, 8443)
            val ok = if (demo) first else tries.firstOrNull { port ->
                try { java.net.Socket().use { it.connect(java.net.InetSocketAddress(d.ip, port), 1200); true } } catch (_: Exception) { false }
            }
            runOnUiThread {
                if (ok != null) {
                    if (ok != d.httpPort) { d.httpPort = ok; adapter.notifyDataSetChanged() }
                    setStatus("${d.ip} web page on port $ok"); launch(webUrl(d.ip, ok))
                } else {
                    toast("${d.ip} didn't answer on web ports ${tries.joinToString(", ")}. Opening port $first anyway.")
                    launch(webUrl(d.ip, first))
                }
            }
        }.start()
    }

    private fun openInBrowser(d: Device) {
        val url = webUrl(d.ip, if (d.httpPort > 0) d.httpPort else 80)
        if (isReachable(d)) { openWhereItAnswers(d); return }
        val sel = selectedNic() ?: run { toast("Pick the adapter on the camera switch first."); return }
        val prefix = if (d.mask.isNotEmpty()) NetUtil.prefixFromMask(d.mask) else 24
        val temp = pickTemp(d.ip, prefix)
        if (!Root.hasSu()) { offSubnetHelp(d, temp, prefix); return }
        if (Root.addTempIp(sel.name, temp, prefix)) {
            tempIps.add(Triple(sel.name, temp, prefix))
            setStatus("Added temp IP $temp on ${sel.name} to reach ${d.ip}")
            launch(url)
            toast("Temp IP $temp added so you can reach ${d.ip}. It clears on next Find or when you close the app.")
        } else toast("Could not add a temporary IP (root refused).")
    }

    private fun changeIp(d: Device) {
        val pad = dp(16)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(pad, pad, pad, 0) }
        val ip = EditText(this).apply { hint = "New IP"; setText(d.ip); inputType = InputType.TYPE_CLASS_TEXT }
        val mask = EditText(this).apply { hint = "Subnet mask"; setText(if (d.mask.isNotEmpty()) d.mask else "255.255.255.0") }
        val gw = EditText(this).apply { hint = "Gateway"; setText(d.gateway) }
        box.addView(ip); box.addView(mask); box.addView(gw)
        AlertDialog.Builder(this)
            .setTitle("Change IP — ${d.ip}")
            .setView(box)
            .setPositiveButton("Apply") { _, _ ->
                runWithReach(d, "Change IP") {
                    IpChange.setIp(d, u(), p(), ip.text.toString().trim(), mask.text.toString().trim(), gw.text.toString().trim())
                }
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun factoryReset(d: Device) {
        val full = CheckBox(this).apply { text = "Full reset — also wipes network + admin password"; val pd = dp(16); setPadding(pd, pd, pd, 0) }
        AlertDialog.Builder(this)
            .setTitle("Factory reset — ${d.ip}")
            .setMessage("Resets the camera to factory defaults. Needs the admin login.")
            .setView(full)
            .setPositiveButton("Reset") { _, _ ->
                runWithReach(d, "Factory reset") {
                    if (d.brand == "Hikvision") { val r = Hik.factoryReset(d, u(), p(), full.isChecked); if (r.ok) r else Onvif.factoryReset(d, u(), p(), full.isChecked) }
                    else Onvif.factoryReset(d, u(), p(), full.isChecked)
                }
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun reboot(d: Device) {
        AlertDialog.Builder(this).setTitle("Reboot ${d.ip}?")
            .setPositiveButton("Reboot") { _, _ ->
                runWithReach(d, "Reboot") {
                    if (d.brand == "Hikvision") { val r = Hik.reboot(d, u(), p()); if (r.ok) r else Onvif.reboot(d, u(), p()) }
                    else Onvif.reboot(d, u(), p())
                }
            }.setNegativeButton("Cancel", null).show()
    }

    private fun resetHelp(d: Device) {
        val tv = TextView(this).apply {
            text = buildResetText(d); typeface = android.graphics.Typeface.MONOSPACE; textSize = 12f
            val pd = dp(14); setPadding(pd, pd, pd, pd); setTextIsSelectable(true)
        }
        val scroll = ScrollView(this).apply { addView(tv) }
        AlertDialog.Builder(this).setTitle("Reset help — ${d.ip}").setView(scroll)
            .setPositiveButton("Close", null)
            .setNeutralButton("Copy serial/MAC/date") { _, _ ->
                (getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                    .setPrimaryClip(android.content.ClipData.newPlainText("info",
                        "IP: ${d.ip}\nMAC: ${d.mac}\nModel: ${d.model}\nSerial: ${d.serial}\nDate: ${today()}"))
            }.show()
    }

    /** Ensure reachability (temp IP if off-subnet + root), run op off the UI thread, show the result. */
    private fun runWithReach(d: Device, title: String, op: () -> OpResult) {
        if (u().isEmpty()) { toast("Enter the camera's admin user + password first."); return }
        val sel = selectedNic()
        setStatus("$title on ${d.ip}…")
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
                        .setMessage(r.message).setPositiveButton("OK", null).show()
                }
                setStatus("$title: ${if (r.ok) "done" else "failed"}")
            } catch (e: Exception) { setStatus("$title error: ${e.message}") }
            finally { if (temp != null) Root.delTempIp(temp.first, temp.second, temp.third) }
        }.start()
    }

    private fun buildResetText(d: Device): String {
        val brand = if (d.brand.isEmpty()) "(unknown — check the label)" else d.brand
        val sb = StringBuilder()
        sb.append("Reset this camera — the physical button, and the no-password routes.\n")
        sb.append("No password cracking; these are the manufacturer-supported ways.\n")
        sb.append("=".repeat(58)).append('\n')
        sb.append("This device:\n")
        sb.append("   IP     : ${d.ip}\n   MAC    : ${d.mac}\n   Vendor : ${d.vendor}\n")
        sb.append("   Brand  : $brand\n   Model  : ${d.model}\n   Serial : ${d.serial}\n")
        sb.append("   Today  : ${today()}   (manufacturer reset codes are tied to this date)\n")
        sb.append("=".repeat(58)).append("\n\n")
        sb.append(ResetGuide.physicalBlock(brand, d.model)).append('\n')
        sb.append("(Matched to the brand/series. The exact button spot is on the\n model's own label — the form factor decides where it hides.)\n\n")
        sb.append("-".repeat(58)).append('\n')
        sb.append("LOCKED OUT (no button, or it won't default) — manufacturer reset:\n")
        when {
            brand == "Hikvision" -> {
                sb.append("  - Newer firmware: SADP -> 'Forgot Password' -> Export the file,\n")
                sb.append("    send it to your Hik dealer/support the SAME day.\n")
                sb.append("  - Older firmware: give them the Serial + today's date above.\n")
                sb.append("  - They return a reset code valid for that date; enter it in SADP.\n")
            }
            brand == "Dahua" || brand == "Honeywell" || brand == "Amcrest" || brand == "Lorex" -> {
                sb.append("  - Reset email / security questions set at activation: 'Forgot\n")
                sb.append("    password' on the login page -> temporary code -> new password.\n")
                sb.append("  - Otherwise give Dahua support the Serial + today's date for a\n")
                sb.append("    temporary password (ConfigTool shows the same serial).\n")
            }
            else -> {
                sb.append("  - Most brands reset a forgotten password from the serial + date,\n")
                sb.append("    or a reset email set at setup. Give support Serial+MAC+date.\n")
                sb.append("  - ONVIF cameras: the physical button above is the sure route.\n")
            }
        }
        return sb.toString()
    }

    // ---- export report ----
    private fun showExport() {
        if (scanning) { toast("Wait for the scan to finish, then Export."); return }
        val all = synchronized(lock) { ordered.toList() }.sortedBy { Report.ipSortKey(it.ip) }
        if (all.isEmpty()) { toast("Nothing to export yet — run Find first."); return }

        val pad = dp(16)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(pad, dp(8), pad, 0) }
        fun header(t: String) = TextView(this).apply {
            text = t; textSize = 15f; setTypeface(typeface, android.graphics.Typeface.BOLD); setPadding(0, dp(12), 0, dp(2))
        }

        box.addView(header("Columns"))
        val colBoxes = Report.COLS.mapIndexed { i, c ->
            CheckBox(this).apply { text = c; isChecked = Report.colChecked[i] }.also { box.addView(it) }
        }

        box.addView(header("Devices"))
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        val allBtn = Button(this).apply { text = "All" }
        val noneBtn = Button(this).apply { text = "None" }
        row.addView(allBtn); row.addView(noneBtn); box.addView(row)
        val devBoxes = all.map { d ->
            val b = if (d.brand.isNotEmpty()) d.brand else d.vendor
            CheckBox(this).apply {
                text = (d.ip + "   " + b + (if (d.model.isNotEmpty()) " " + d.model else "")).trim(); isChecked = true
            }.also { box.addView(it) }
        }
        allBtn.setOnClickListener { devBoxes.forEach { it.isChecked = true } }
        noneBtn.setOnClickListener { devBoxes.forEach { it.isChecked = false } }

        box.addView(header("Format"))
        val rg = RadioGroup(this)
        val fmtButtons = listOf("PDF report", "CSV (opens in Excel)", "HTML page (web browser)").map {
            RadioButton(this).apply { text = it; id = View.generateViewId() }.also { b -> rg.addView(b) }
        }
        rg.check(fmtButtons[Report.lastFormat.coerceIn(0, 2)].id)
        box.addView(rg)
        box.addView(TextView(this).apply {
            text = "Model / serial / snapshots use the User / Password above."; textSize = 12f; setPadding(0, dp(6), 0, dp(6))
        })

        AlertDialog.Builder(this)
            .setTitle("Export report")
            .setView(ScrollView(this).apply { addView(box) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Export") { _, _ ->
                for (i in colBoxes.indices) Report.colChecked[i] = colBoxes[i].isChecked
                val fmt = fmtButtons.indexOfFirst { it.id == rg.checkedRadioButtonId }.coerceAtLeast(0)
                Report.lastFormat = fmt
                val cols = Report.COLS.filterIndexed { i, _ -> colBoxes[i].isChecked }.toMutableList()
                val snap = fmt != 1 && cols.contains(Report.SNAP)
                if (fmt == 1) cols.remove(Report.SNAP)                    // a CSV is text only — no pictures
                val devs = all.filterIndexed { i, _ -> devBoxes[i].isChecked }
                when {
                    cols.isEmpty() -> toast("Pick at least one column.")
                    devs.isEmpty() -> toast("Pick at least one device.")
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
        setStatus(when { lookup -> "Reading model / serial / heads…"; snap -> "Grabbing pictures…"; else -> "Writing report…" })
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
                setStatus("Grabbing pictures 0/${cams.size}…")
                val done = java.util.concurrent.atomic.AtomicInteger()
                val pool = Executors.newFixedThreadPool(4)
                for (d in cams) pool.execute {
                    try { Report.grabThumbs(d, user, pass).let { if (it.isNotEmpty()) snaps[d.key] = it } } catch (_: Exception) {}
                    setStatus("Grabbing pictures ${done.incrementAndGet()}/${cams.size}…")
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
                if (file == null) { setStatus("Could not write the report."); return@runOnUiThread }
                setStatus(if (snap) "Report ready — pictures from ${snaps.size} of ${cams.size} cameras." else "Report ready.")
                reportReady(file, fmt)
            }
        }.start()
    }

    private fun reportReady(file: java.io.File, fmt: Int) {
        pendingReport = file
        val uri = FileProvider.getUriForFile(this, "$packageName.files", file)
        val mime = when (fmt) { 0 -> "application/pdf"; 1 -> "text/csv"; else -> "text/html" }
        AlertDialog.Builder(this)
            .setTitle("Report ready")
            .setMessage(file.name)
            .setPositiveButton("Share…") { _, _ ->
                val i = Intent(Intent.ACTION_SEND).apply {
                    type = mime
                    putExtra(Intent.EXTRA_STREAM, uri)
                    putExtra(Intent.EXTRA_SUBJECT, "TotalCamFinder report")
                    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                }
                try { startActivity(Intent.createChooser(i, "Share report")) } catch (e: Exception) { toast(e.message ?: "Share failed") }
            }
            .setNeutralButton("Save to…") { _, _ ->
                when (fmt) { 0 -> savePdf.launch(file.name); 1 -> saveCsv.launch(file.name); else -> saveHtml.launch(file.name) }
            }
            .setNegativeButton("Open") { _, _ ->
                val i = Intent(Intent.ACTION_VIEW).apply { setDataAndType(uri, mime); addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION) }
                try { startActivity(i) } catch (_: Exception) {
                    toast("No app here opens a ${when (fmt) { 0 -> "PDF"; 1 -> "CSV"; else -> "web page" }} file — use Share or Save instead.")
                }
            }.show()
    }

    private fun copyReportTo(uri: Uri?) {
        val f = pendingReport ?: return
        if (uri == null) return
        try {
            contentResolver.openOutputStream(uri)?.use { out -> f.inputStream().use { it.copyTo(out) } }
            toast("Saved ${f.name}")
        } catch (e: Exception) { toast("Save failed: ${e.message}") }
    }

    // ---- login ----
    private fun setPass(p: String) { settingPass = true; try { passField.setText(p) } finally { settingPass = false } }

    private fun showLoggedIn(user: String, lookUp: Boolean) {
        loginState.text = "✓ Logged in as $user  (saved — tap ▾ to switch or forget)"
        loginState.setTextColor(Color.rgb(33, 130, 60))
        if (!lookUp || scanning) return
        val found = synchronized(lock) { ordered.toList() }
        if (found.isEmpty()) return
        val us = u(); val ps = p()
        setStatus("Logging in to the cameras found…")
        Thread { detailsPass(us, ps, null); setStatus("Login used on the cameras found.") }.start()
    }

    private fun login() {
        val us = u(); val ps = p()
        if (us.isEmpty() || ps.isEmpty()) {
            loginState.text = "Type the user name and password, then press Login"; loginState.setTextColor(Color.rgb(178, 34, 34)); return
        }
        Logins.remember(this, us, ps)
        (getSystemService(Context.INPUT_METHOD_SERVICE) as android.view.inputmethod.InputMethodManager)
            .hideSoftInputFromWindow(passField.windowToken, 0)
        showLoggedIn(us, true)
    }

    private fun pickSavedLogin() {
        val list = Logins.all(this)
        if (list.isEmpty()) { toast("No saved logins yet — type the user and password, then press Login."); return }
        val labels = list.map { Logins.label(list, it) }.toTypedArray()
        AlertDialog.Builder(this).setTitle("Saved logins")
            .setItems(labels) { _, i ->
                val l = list[i]; userField.setText(l.user); setPass(l.password); Logins.use(this, l); showLoggedIn(l.user, true)
            }
            .setNeutralButton("Forget one…") { _, _ ->
                AlertDialog.Builder(this).setTitle("Forget which login?")
                    .setItems(labels) { _, i -> Logins.forget(this, list[i]); setPass(""); loginState.text = "Login forgotten — type a password and press Login" }
                    .setNegativeButton("Cancel", null).show()
            }
            .setNegativeButton("Close", null).show()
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
        showBuy("The free trial has ended.")
        return false
    }

    private fun showBuy(reason: String?) {
        if (License.isFull(this)) { toast("You have the full version — thank you!"); return }
        val price = License.price()
        val msg = (if (reason != null) "$reason\n\n" else "") +
            "The full version unlocks for good, one-time purchase${if (price.isNotEmpty()) " ($price)" else ""}:\n\n" +
            "• Change IP — every brand\n• Live view of every head\n• Reports (PDF / Excel / web) with pictures\n" +
            "• Projects — scan a site in parts, one report\n• Factory reset and reboot\n\n" +
            "Free forever: find cameras, open them in the browser, reset help."
        AlertDialog.Builder(this).setTitle("TotalCamFinder full version").setMessage(msg)
            .setPositiveButton("Buy") { _, _ -> if (!License.buy(this)) toast("Google Play isn't ready — check the internet and try again.") }
            .setNegativeButton("Not now", null).show()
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
            AlertDialog.Builder(this).setTitle("Projects")
                .setMessage("A project keeps several scans of one site (when not every camera can be online at once) and exports them as one report — doubles removed, IP conflicts marked red.")
                .setPositiveButton("New project") { _, _ -> newProject() }
                .setNeutralButton("Open…") { _, _ -> openProject() }
                .setNegativeButton("Close", null).show()
            return
        }
        val merged = pr.merge()
        val pad = dp(16)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(pad, dp(8), pad, 0) }
        fun header(t: String) = TextView(this).apply { text = t; textSize = 15f; setTypeface(typeface, android.graphics.Typeface.BOLD); setPadding(0, dp(10), 0, dp(4)) }
        val conflicts = merged.count { it.conflict }; val moved = merged.count { it.ipChanged }
        box.addView(TextView(this).apply {
            text = "${merged.size} device(s) in ${pr.parts.size} part(s)" +
                (if (conflicts > 0) "  ·  $conflicts with an IP conflict (red)" else "") +
                (if (moved > 0) "  ·  $moved changed IP (yellow)" else "")
        })
        box.addView(header("Parts  (tap one to remove it)"))
        if (pr.parts.isEmpty()) box.addView(TextView(this).apply { text = "No parts yet — run Find, then tap Add current scan." })
        var dlg: AlertDialog? = null
        for (part in pr.parts) box.addView(TextView(this).apply {
            text = part.toString(); setPadding(0, dp(6), 0, dp(6))
            setOnClickListener {
                AlertDialog.Builder(this@MainActivity).setTitle("Remove ${part.label}?")
                    .setPositiveButton("Remove") { _, _ -> pr.parts.remove(part); pr.save(); dlg?.dismiss(); showProject() }
                    .setNegativeButton("Cancel", null).show()
            }
        })
        box.addView(header("All devices"))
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
            addView(Button(this@MainActivity).apply { text = "New"; setOnClickListener { dlg?.dismiss(); newProject() } })
            addView(Button(this@MainActivity).apply { text = "Open…"; setOnClickListener { dlg?.dismiss(); openProject() } })
        })
        dlg = AlertDialog.Builder(this).setTitle("Project: ${pr.name}")
            .setView(ScrollView(this).apply { addView(box) })
            .setPositiveButton("Add current scan") { _, _ -> addScanToProject(pr) }
            .setNeutralButton("Export one report") { _, _ -> exportProject(pr) }
            .setNegativeButton("Close", null).create()
        dlg.show()
    }

    private fun newProject() {
        val name = EditText(this).apply { hint = "Site name, e.g. Oakville plaza"; val pd = dp(16); setPadding(pd, pd, pd, pd) }
        AlertDialog.Builder(this).setTitle("New project").setView(name)
            .setPositiveButton("Create") { _, _ ->
                val pr = Project.create(filesDir, name.text.toString())
                project = pr; prefs().edit().putString("lastProject", pr.file.path).apply()
                showProject()
            }.setNegativeButton("Cancel", null).show()
    }

    private fun openProject() {
        val files = Project.list(filesDir)
        if (files.isEmpty()) { toast("No saved projects yet."); return }
        AlertDialog.Builder(this).setTitle("Open project")
            .setItems(files.map { it.nameWithoutExtension }.toTypedArray()) { _, i ->
                try {
                    project = Project.load(files[i]); prefs().edit().putString("lastProject", files[i].path).apply(); showProject()
                } catch (e: Exception) { toast("Couldn't open it: ${e.message}") }
            }.setNegativeButton("Cancel", null).show()
    }

    private fun addScanToProject(pr: Project) {
        if (scanning) { toast("Wait for the scan to finish."); return }
        val devs = synchronized(lock) { ordered.toList() }
        if (devs.isEmpty()) { toast("Run Find first, then add the scan to the project."); return }
        val user = u(); val pass = p()
        progress.visibility = View.VISIBLE
        setStatus("Adding to the project — reading details and pictures…")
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
            try { pr.save() } catch (e: Exception) { toast("Couldn't save the project: ${e.message}") }
            runOnUiThread {
                progress.visibility = View.GONE
                setStatus("${part.label} added to ${pr.name}: ${devs.size} device(s).")
                showProject()
            }
        }.start()
    }

    private fun exportProject(pr: Project) {
        val merged = pr.merge()
        if (merged.isEmpty()) { toast("The project has no devices yet."); return }
        val fmts = arrayOf("PDF report", "CSV (opens in Excel)", "HTML page (web browser)")
        AlertDialog.Builder(this).setTitle("Export one report — ${pr.name}")
            .setSingleChoiceItems(fmts, Report.lastFormat) { d, fmt ->
                d.dismiss(); Report.lastFormat = fmt
                val cols = Report.COLS.filterIndexed { i, _ -> Report.colChecked[i] }.toMutableList()
                if (fmt == 1) cols.remove(Report.SNAP)
                if (merged.any { it.notes.isNotEmpty() }) cols.add(Report.NOTES)
                val devs = merged.map { it.dev }.sortedBy { Report.ipSortKey(it.ip) }
                val snaps = HashMap<String, List<String?>>()
                for (m in merged) m.snapshots?.let { snaps[m.dev.key] = it }
                val ex = ReportExtras("TotalCamFinder — ${pr.name}", "${pr.parts.size} part(s)",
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
                    runOnUiThread { if (file == null) toast("Could not write the report.") else reportReady(file, fmt) }
                }.start()
            }.setNegativeButton("Cancel", null).show()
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
        AlertDialog.Builder(this).setTitle("Set the tester's IP")
            .setMessage(msg)
            .setPositiveButton("Open network settings") { _, _ ->
                (getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                    .setPrimaryClip(android.content.ClipData.newPlainText("ip", temp))
                openNetworkSettings()
            }
            .setNegativeButton("Close", null)
            .show()
    }

    private fun openNetworkSettings() {
        // Ethernet page if the tester's Android has one, else Network, else main Settings.
        for (a in arrayOf("android.settings.ETHERNET_SETTINGS", android.provider.Settings.ACTION_WIRELESS_SETTINGS,
                          android.provider.Settings.ACTION_SETTINGS)) {
            try { startActivity(Intent(a).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)); return } catch (_: Exception) { }
        }
        toast("Open the tester's Settings → Ethernet")
    }

    private fun clearTempIps() { for (t in tempIps) Root.delTempIp(t.first, t.second, t.third); tempIps.clear() }
    private fun launch(url: String) { try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) } catch (e: Exception) { toast(e.message ?: "open failed") } }
    // Menu: "More apps from us" (the shared list of our other apps).
    override fun onCreateOptionsMenu(menu: android.view.Menu): Boolean {
        menu.add(0, 1, 0, "More apps from us")
        return true
    }

    override fun onOptionsItemSelected(item: android.view.MenuItem): Boolean {
        if (item.itemId == 1) { MoreApps.show(this); return true }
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
            val typeStr = if (d.type.isNotEmpty() && d.type != "?") "  ·  ${d.type}" else ""
            t1.text = "${d.ip}    $brand$typeStr"
            val bits = listOfNotNull(d.vendor.ifEmpty { null }, d.model.ifEmpty { null },
                if (d.heads > 1) "${d.heads} heads" else null,
                if (d.serial.isNotEmpty()) "S/N ${d.serial}" else null,
                d.mac.ifEmpty { null }, "Web ${if (d.httpPort > 0) d.httpPort else 80}", d.source.ifEmpty { null },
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
