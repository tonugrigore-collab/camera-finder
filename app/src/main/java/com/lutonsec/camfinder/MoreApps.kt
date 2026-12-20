package com.lutonsec.camfinder

import android.app.Activity
import android.app.AlertDialog
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.widget.Toast
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.util.Locale

/**
 * "More apps from us": the shared list of Grigore's apps (the same apps.json every app reads).
 * Only the list is downloaded; nothing about the user or the network is sent. This app is left out of the list.
 */
object MoreApps {
    const val URL_JSON = "https://totalnotes.pages.dev/apps.json"
    private const val SELF = "totalcamfinder"

    private class App(val name: String, val line: String, val play: String?, val web: String?)

    fun show(act: Activity) {
        Thread {
            val apps = try { load() } catch (_: Exception) { null }
            act.runOnUiThread {
                if (act.isFinishing) return@runOnUiThread
                if (apps.isNullOrEmpty()) {
                    Toast.makeText(act, "Couldn't load the list. Check the internet and try again.", Toast.LENGTH_LONG).show()
                    return@runOnUiThread
                }
                val labels = apps.map { if (it.line.isNotEmpty()) "${it.name}\n${it.line}" else it.name }.toTypedArray()
                AlertDialog.Builder(act).setTitle("More apps from us")
                    .setItems(labels) { _, i -> open(act, apps[i]) }
                    .setNegativeButton("Close", null).show()
            }
        }.start()
    }

    private fun load(): List<App> {
        val c = URL(URL_JSON).openConnection() as HttpURLConnection
        c.connectTimeout = 8000; c.readTimeout = 8000
        val text = try { c.inputStream.bufferedReader().use { it.readText() } } finally { c.disconnect() }
        val arr = JSONObject(text).getJSONArray("apps")
        val lang = Locale.getDefault().language
        val out = ArrayList<App>()
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            if (o.optString("id") == SELF) continue
            val lines = o.optJSONObject("line")
            val line = lines?.optString(lang)?.takeIf { it.isNotEmpty() } ?: lines?.optString("en") ?: ""
            out.add(App(o.optString("name"), line,
                o.optString("play").takeIf { it.isNotEmpty() }, o.optString("web").takeIf { it.isNotEmpty() }))
        }
        return out
    }

    private fun open(act: Activity, a: App) {
        val uris = ArrayList<Uri>()
        if (a.play != null) {
            uris.add(Uri.parse("market://details?id=${a.play}"))
            uris.add(Uri.parse("https://play.google.com/store/apps/details?id=${a.play}"))
        }
        if (a.web != null) uris.add(Uri.parse(a.web))
        for (u in uris) {
            try { act.startActivity(Intent(Intent.ACTION_VIEW, u)); return } catch (_: ActivityNotFoundException) {}
        }
        Toast.makeText(act, "No app here can open this link.", Toast.LENGTH_LONG).show()
    }
}
