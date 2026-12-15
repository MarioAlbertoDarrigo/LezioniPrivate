package net.oxog.phonebox.deskpanel

import android.content.res.Configuration
import android.view.ViewGroup
import android.webkit.WebView
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** The panel's "Follow system" theme reads the phone's setting over the bridge, not from the activity's dark theme. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class MainActivitySystemThemeTest {
    private fun withPanel(night: String, check: (MainActivity, WebView) -> Unit) {
        RuntimeEnvironment.setQualifiers("+$night")
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        try {
            val activity = controller.get()
            val content = activity.findViewById<ViewGroup>(android.R.id.content)
            check(activity, content.getChildAt(0) as WebView)
        } finally {
            controller.destroy()
        }
    }

    private fun systemTheme(activity: MainActivity, web: WebView, key: String? = null): String {
        val bridge: Any = shadowOf(web).getJavascriptInterface("Android")
        val field = MainActivity::class.java.getDeclaredField("bridgeKey").apply { isAccessible = true }
        val method = bridge.javaClass.getMethod("systemTheme", String::class.java)
        return method.invoke(bridge, key ?: field.get(activity) as String) as String
    }

    private fun setSystemFontScale(activity: MainActivity, web: WebView, enabled: Boolean, key: String? = null) {
        val bridge: Any = shadowOf(web).getJavascriptInterface("Android")
        val field = MainActivity::class.java.getDeclaredField("bridgeKey").apply { isAccessible = true }
        val method = bridge.javaClass.getMethod("setSystemFontScale", String::class.java, Boolean::class.javaPrimitiveType)
        method.invoke(bridge, key ?: field.get(activity) as String, enabled)
    }

    @Test
    fun reportsALightPhone() = withPanel("notnight") { activity, web ->
        assertEquals("light", systemTheme(activity, web))
    }

    @Test
    fun reportsADarkPhone() = withPanel("night") { activity, web ->
        assertEquals("dark", systemTheme(activity, web))
    }

    @Test
    fun answersNothingWithoutTheBridgeKey() = withPanel("notnight") { activity, web ->
        assertEquals("", systemTheme(activity, web, "wrong"))
    }

    @Test
    fun tellsThePanelWhenTheSettingChanges() = withPanel("notnight") { activity, web ->
        RuntimeEnvironment.setQualifiers("+night")
        activity.onConfigurationChanged(Configuration(activity.resources.configuration))
        assertEquals("window.onAndroidTheme && window.onAndroidTheme()", shadowOf(web).lastEvaluatedJavascript)
        assertEquals("dark", systemTheme(activity, web))
    }

    @Test
    fun textZoomFollowsSystemFontScaleUnlessPinnedTo100() = withPanel("notnight") { activity, web ->
        assertEquals(100, web.settings.textZoom)
        val scaledConfig = Configuration(activity.resources.configuration).apply { fontScale = 1.3f }
        activity.resources.updateConfiguration(scaledConfig, activity.resources.displayMetrics)
        activity.onConfigurationChanged(scaledConfig)
        assertEquals(130, web.settings.textZoom)

        // Pinning to 100 disables system font scaling
        setSystemFontScale(activity, web, false)
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertEquals(100, web.settings.textZoom)

        // Re-enabling restores system fontScale
        setSystemFontScale(activity, web, true)
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertEquals(130, web.settings.textZoom)
    }
}
