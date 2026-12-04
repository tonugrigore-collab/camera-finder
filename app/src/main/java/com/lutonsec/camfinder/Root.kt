package com.lutonsec.camfinder

import java.io.BufferedReader
import java.io.File
import java.io.InputStreamReader

/**
 * Root helpers for a camera tester (handheld testers are rooted). Used for two things a stock Android
 * can't do: add a temporary IP to reach an off-subnet camera, and read the ARP table. Everything degrades
 * gracefully when root isn't available.
 */
object Root {
    @Volatile private var su: String? = null
    @Volatile private var lastCheck = 0L

    // Testers often have su outside the app's PATH, so try the usual places too.
    private val suPaths = arrayOf("su", "/system/xbin/su", "/system/bin/su", "/sbin/su", "/su/bin/su",
                                  "/system/sbin/su", "/vendor/bin/su", "/data/local/xbin/su", "/data/local/bin/su")

    fun hasSu(): Boolean {
        if (su != null) return true
        val now = System.currentTimeMillis()
        if (now - lastCheck < 30_000) return false      // re-check now and then (root may be granted later)
        lastCheck = now
        for (path in suPaths) {
            try {
                if (path.startsWith("/") && !File(path).exists()) continue
                val p = ProcessBuilder(path, "-c", "id").redirectErrorStream(true).start()
                val out = BufferedReader(InputStreamReader(p.inputStream)).readText()
                p.waitFor()
                if (out.contains("uid=0")) { su = path; return true }
            } catch (_: Exception) { }
        }
        return false
    }

    /** Run a command as root. Returns combined output, or null if root isn't available. */
    fun run(cmd: String): String? {
        if (!hasSu()) return null
        return try {
            val p = ProcessBuilder(su!!, "-c", cmd).redirectErrorStream(true).start()
            val out = BufferedReader(InputStreamReader(p.inputStream)).readText()
            p.waitFor()
            out
        } catch (_: Exception) { null }
    }

    fun addTempIp(iface: String, ip: String, prefix: Int): Boolean {
        val r = run("ip addr add $ip/$prefix dev $iface")
        return r != null && !r.contains("Operation not permitted", true)
    }

    fun delTempIp(iface: String, ip: String, prefix: Int) { run("ip addr del $ip/$prefix dev $iface") }

    /** /proc/net/arp contents (tries plain read first, then root). May be empty on locked-down non-root devices. */
    fun readArp(): String {
        try { val f = File("/proc/net/arp"); if (f.canRead()) { val t = f.readText(); if (t.lines().size > 1) return t } } catch (_: Exception) {}
        return run("cat /proc/net/arp") ?: ""
    }
}
