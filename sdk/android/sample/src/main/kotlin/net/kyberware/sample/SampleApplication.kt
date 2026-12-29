package net.kyberware.sample

import android.app.Application
import net.kyberware.sdk.Kyberware
import net.kyberware.sdk.KyberwareConsent
import net.kyberware.sdk.KyberwareLogLevel
import net.kyberware.sdk.kyberwareConfig

/**
 * Initialises the SDK once, before any activity exists. Doing it here rather than in an activity
 * lets the SDK observe the activity lifecycle from the very first `onCreate`, so an App Link that
 * cold starts the application is reported as `link_open`. [MainActivity] calls
 * [Kyberware.initialize] as well; the second call is a no-op that returns the same client.
 */
class SampleApplication : Application() {
    override fun onCreate() {
        super.onCreate()
        Kyberware.initialize(
            this,
            kyberwareConfig(BuildConfig.KYBERWARE_ENDPOINT, BuildConfig.KYBERWARE_SDK_KEY) {
                // The host of your short links, as in the manifest. Without it, the SDK neither reports nor returns a link.
                linkHosts(setOf("link.example.sk"))
                // Nothing is consented until the person decides. The sample asks on its first screen.
                consent(KyberwareConsent.denied())
                // The SDK sends no device signals. This is also its default; it is here so that the choice is visible.
                probabilisticSignals(false)
                logLevel(if (BuildConfig.DEBUG) KyberwareLogLevel.DEBUG else KyberwareLogLevel.WARN)
            },
        )
    }
}
