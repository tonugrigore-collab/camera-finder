package com.lutonsec.camfinder

import android.content.Context
import android.view.View
import android.view.ViewGroup
import android.widget.TextView
import org.json.JSONObject
import java.util.Locale

/**
 * App languages. English text is the key; assets/i18n/<lang>.json maps it to the translation
 * (the same files are built into the Windows app). Missing entries fall back to English.
 * Placeholders are {0}, {1}… Leading/trailing spaces and line breaks are kept as written.
 */
object L {
    val LANGS = listOf("" to "Automatic", "en" to "English", "ro" to "Română", "ru" to "Русский", "fr" to "Français", "es" to "Español")
    private val SUPPORTED = setOf("ro", "ru", "fr", "es")
    private var map: Map<String, String> = emptyMap()
    var lang = "en"; private set

    fun chosen(ctx: Context): String = ctx.getSharedPreferences("i18n", 0).getString("lang", "") ?: ""

    fun choose(ctx: Context, code: String) {
        ctx.getSharedPreferences("i18n", 0).edit().putString("lang", code).apply()
        init(ctx)
    }

    fun init(ctx: Context) {
        val pick = chosen(ctx).ifEmpty { Locale.getDefault().language }
        lang = if (pick in SUPPORTED) pick else "en"
        map = if (lang == "en") emptyMap() else try {
            val o = JSONObject(ctx.assets.open("i18n/$lang.json").bufferedReader(Charsets.UTF_8).use { it.readText() })
            val m = HashMap<String, String>(o.length() * 2)
            for (k in o.keys()) m[k] = o.getString(k)
            m
        } catch (_: Exception) { emptyMap() }
    }

    fun t(s: String, vararg args: Any?): String {
        var a = 0; var b = s.length
        while (a < b && s[a].isWhitespace()) a++
        while (b > a && s[b - 1].isWhitespace()) b--
        val core = s.substring(a, b)
        var out = s.substring(0, a) + (map[core] ?: core) + s.substring(b)
        for (i in args.indices) out = out.replace("{$i}", args[i]?.toString() ?: "")
        return out
    }

    /** Translates the texts and hints written in a layout file. */
    fun apply(v: View) {
        if (v is TextView) {
            v.text?.toString()?.let { if (it.isNotEmpty()) v.text = t(it) }
            v.hint?.toString()?.let { if (it.isNotEmpty()) v.hint = t(it) }
        }
        if (v is ViewGroup) for (i in 0 until v.childCount) apply(v.getChildAt(i))
    }
}
