package com.lutonsec.camfinder

import android.app.Activity
import android.content.Context
import com.android.billingclient.api.AcknowledgePurchaseParams
import com.android.billingclient.api.BillingClient
import com.android.billingclient.api.BillingClientStateListener
import com.android.billingclient.api.BillingFlowParams
import com.android.billingclient.api.BillingResult
import com.android.billingclient.api.PendingPurchasesParams
import com.android.billingclient.api.ProductDetails
import com.android.billingclient.api.Purchase
import com.android.billingclient.api.QueryProductDetailsParams
import com.android.billingclient.api.QueryPurchasesParams

/**
 * Trial + full version. 7 days with everything from the first start; after that the free version finds cameras,
 * opens them in the browser and shows reset help. The full version (one-time Google Play purchase
 * "full_version") unlocks everything for good. The trial start is kept in the app's settings, which Android
 * backs up to the user's Google account, so reinstalling doesn't restart it.
 * Debug builds (the APK installed by hand on the tester) are always full.
 */
object License {
    const val PRODUCT = "full_version"
    const val TRIAL_DAYS = 7
    private const val PREFS = "totalcamfinder"

    private var client: BillingClient? = null
    private var details: ProductDetails? = null
    var onChange: (() -> Unit)? = null

    private fun prefs(ctx: Context) = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun init(ctx: Context) {
        val p = prefs(ctx)
        if (!p.contains("trialStart")) p.edit().putLong("trialStart", System.currentTimeMillis()).apply()
        if (BuildConfig.DEBUG) return
        val c = BillingClient.newBuilder(ctx.applicationContext)
            .setListener { r, purchases -> if (r.responseCode == BillingClient.BillingResponseCode.OK) handle(ctx, purchases) }
            .enablePendingPurchases(PendingPurchasesParams.newBuilder().enableOneTimeProducts().build())
            .build()
        client = c
        c.startConnection(object : BillingClientStateListener {
            override fun onBillingSetupFinished(r: BillingResult) {
                if (r.responseCode != BillingClient.BillingResponseCode.OK) return
                c.queryPurchasesAsync(QueryPurchasesParams.newBuilder().setProductType(BillingClient.ProductType.INAPP).build()) { _, list ->
                    val owned = list.any { it.products.contains(PRODUCT) && it.purchaseState == Purchase.PurchaseState.PURCHASED }
                    // A refund removes the purchase: then go back to the free version.
                    if (!owned && prefs(ctx).getBoolean("full", false)) { prefs(ctx).edit().putBoolean("full", false).apply(); onChange?.invoke() }
                    handle(ctx, list)
                }
                val q = QueryProductDetailsParams.newBuilder().setProductList(listOf(
                    QueryProductDetailsParams.Product.newBuilder().setProductId(PRODUCT).setProductType(BillingClient.ProductType.INAPP).build()
                )).build()
                c.queryProductDetailsAsync(q) { _, res -> details = res.productDetailsList.firstOrNull() }
            }
            override fun onBillingServiceDisconnected() {}
        })
    }

    private fun handle(ctx: Context, purchases: List<Purchase>?) {
        for (pu in purchases ?: return) {
            if (!pu.products.contains(PRODUCT) || pu.purchaseState != Purchase.PurchaseState.PURCHASED) continue
            if (!prefs(ctx).getBoolean("full", false)) { prefs(ctx).edit().putBoolean("full", true).apply(); onChange?.invoke() }
            if (!pu.isAcknowledged)
                client?.acknowledgePurchase(AcknowledgePurchaseParams.newBuilder().setPurchaseToken(pu.purchaseToken).build()) { }
        }
    }

    fun isFull(ctx: Context) = BuildConfig.DEBUG || prefs(ctx).getBoolean("full", false)

    fun trialDaysLeft(ctx: Context): Int {
        val start = prefs(ctx).getLong("trialStart", System.currentTimeMillis())
        val left = TRIAL_DAYS - ((System.currentTimeMillis() - start) / 86_400_000L).toInt()
        return left.coerceIn(0, TRIAL_DAYS)
    }

    /** Everything allowed? (full version, or still in the trial) */
    fun allowed(ctx: Context) = isFull(ctx) || trialDaysLeft(ctx) > 0

    fun price(): String = try { details?.oneTimePurchaseOfferDetails?.formattedPrice ?: "" } catch (_: Exception) { "" }

    fun buy(a: Activity): Boolean {
        val c = client ?: return false
        val d = details ?: return false
        val params = BillingFlowParams.newBuilder().setProductDetailsParamsList(listOf(
            BillingFlowParams.ProductDetailsParams.newBuilder().setProductDetails(d).build())).build()
        return c.launchBillingFlow(a, params).responseCode == BillingClient.BillingResponseCode.OK
    }

    fun status(ctx: Context): String = when {
        isFull(ctx) -> L.t("Full version")
        trialDaysLeft(ctx) > 0 -> if (trialDaysLeft(ctx) == 1) L.t("Trial: 1 day left") else L.t("Trial: {0} days left", trialDaysLeft(ctx))
        else -> L.t("Free version")
    }
}
