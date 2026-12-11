package com.lutonsec.camfinder

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Saved logins (the last one used is filled in at start) and the last DHCP-style values.
 * Passwords are encrypted with a key kept in the Android Keystore — it never leaves this device,
 * so a copied settings file is useless elsewhere.
 */
class SavedLogin(val user: String, val secret: String) {
    val password: String get() = Logins.decrypt(secret)
}

object Logins {
    private const val PREFS = "totalcamfinder"
    private const val KEY_ALIAS = "totalcamfinder-logins"

    fun all(ctx: Context): MutableList<SavedLogin> {
        val a = try { JSONArray(prefs(ctx).getString("logins", "[]")) } catch (_: Exception) { JSONArray() }
        return (0 until a.length()).map { a.getJSONObject(it).let { o -> SavedLogin(o.optString("u"), o.optString("s")) } }.toMutableList()
    }

    fun last(ctx: Context): SavedLogin? = all(ctx).getOrNull(prefs(ctx).getInt("last", -1))

    /** Remember user + password (the same pair isn't saved twice) and make it the one in use. */
    fun remember(ctx: Context, user: String, pass: String): SavedLogin {
        val list = all(ctx)
        var i = list.indexOfFirst { it.user == user && it.password == pass }
        if (i < 0) { list.add(SavedLogin(user, encrypt(pass))); i = list.size - 1 }
        write(ctx, list, i)
        return list[i]
    }

    fun use(ctx: Context, l: SavedLogin) {
        val list = all(ctx); val i = list.indexOfFirst { it.secret == l.secret }
        if (i >= 0) write(ctx, list, i)
    }

    fun forget(ctx: Context, l: SavedLogin) {
        val list = all(ctx)
        val lastSecret = last(ctx)?.secret
        list.removeAll { it.secret == l.secret }
        write(ctx, list, list.indexOfFirst { it.secret == lastSecret })
    }

    /** The name shown in the list — just the user name; "admin (2)" when one name has several passwords. */
    fun label(list: List<SavedLogin>, l: SavedLogin): String {
        var n = 0; var mine = 0
        for (x in list) if (x.user == l.user) { n++; if (x.secret == l.secret) mine = n }
        return if (n > 1) "${l.user}  ($mine)" else l.user
    }

    private fun write(ctx: Context, list: List<SavedLogin>, last: Int) {
        val a = JSONArray(); for (l in list) a.put(JSONObject().put("u", l.user).put("s", l.secret))
        prefs(ctx).edit().putString("logins", a.toString()).putInt("last", last).apply()
    }

    private fun prefs(ctx: Context) = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getEntry(KEY_ALIAS, null) as? KeyStore.SecretKeyEntry)?.let { return it.secretKey }
        val g = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        g.init(KeyGenParameterSpec.Builder(KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
        return g.generateKey()
    }

    fun encrypt(s: String): String = try {
        val c = Cipher.getInstance("AES/GCM/NoPadding"); c.init(Cipher.ENCRYPT_MODE, key())
        Base64.encodeToString(c.iv + c.doFinal(s.toByteArray(Charsets.UTF_8)), Base64.NO_WRAP)
    } catch (_: Exception) { "" }

    fun decrypt(b64: String): String = try {
        val all = Base64.decode(b64, Base64.NO_WRAP)
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, all, 0, 12))
        String(c.doFinal(all, 12, all.size - 12), Charsets.UTF_8)
    } catch (_: Exception) { "" }
}
