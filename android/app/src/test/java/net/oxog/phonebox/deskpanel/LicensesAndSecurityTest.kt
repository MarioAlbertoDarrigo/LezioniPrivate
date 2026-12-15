package net.oxog.phonebox.deskpanel

import android.app.AlertDialog
import android.net.Uri
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowAlertDialog

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class LicensesAndSecurityTest {

    @Test
    fun apkAssetsIncludeLicenseAndNoticeWithBothCopyrightsAndLicensesDialogShowsThem() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        val activity = controller.get()

        val (license, notice) = activity.readLicenseTexts()
        assertTrue(license.contains("MIT License"))
        assertTrue(license.contains("Copyright (c) 2026 Ersin KOÇ"))
        assertFalse(license.contains("Mario Alberto D'Arrigo"))
        assertTrue(notice.contains("Copyright (c) Ersin KOÇ"))
        assertTrue(notice.contains("Copyright (c) 2026 Mario Alberto D'Arrigo"))

        val combined = activity.openSourceLicensesText()
        assertTrue(combined.contains("Copyright (c) 2026 Ersin KOÇ"))
        assertTrue(combined.contains("Copyright (c) 2026 Mario Alberto D'Arrigo"))

        activity.showLicensesDialog()
        val dialog = ShadowAlertDialog.getLatestDialog() as? AlertDialog
        assertNotNull("Expected licenses AlertDialog to be shown", dialog)
        assertTrue(dialog!!.isShowing)

        activity.showManualPairingDialog("10.0.2.2:51820")
        val manualDialog = ShadowAlertDialog.getLatestDialog() as? AlertDialog
        assertNotNull("Expected manual pairing AlertDialog to be shown", manualDialog)
        assertTrue(manualDialog!!.isShowing)

        controller.destroy()
    }

    @Test
    fun manualPairingCodeHostPortAndS1AntiMitmVerification() {
        assertNotNull(AgentLink.PairLink.normalizeManualCode("abcd-2345"))
        assertNull(AgentLink.PairLink.normalizeManualCode("ABCD-01IO")) // ambiguous chars 0, 1, I, O rejected
        assertNull(AgentLink.PairLink.normalizeManualCode("SHORT"))
        val hp = AgentLink.PairLink.parseHostPort("10.0.2.2:51820")
        assertNotNull(hp)
        assertTrue(hp!!.first == "10.0.2.2" && hp.second == 51820)

        // S1: verify PBKDF2-HMAC-SHA256 proof succeeds for the genuine TLS certificate and rejects a MITM certificate
        val code = "ABCD2345"
        val realCert = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        val mitmCert = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210"
        val clientNonce = "00112233445566778899aabbccddeeff"
        val serverNonce = "ffeeddccbbaa99887766554433221100"
        val step2Key = AgentLink.PairLink.deriveStep2Key(code, realCert, clientNonce, serverNonce)
        val serverProof = AgentLink.PairLink.computeServerProof(step2Key, realCert, clientNonce, serverNonce)

        // Genuine server certificate matches
        val verified = AgentLink.PairLink.verifyServerExchange(code, realCert, clientNonce, serverNonce, serverProof, realCert)
        assertNotNull(verified)
        assertTrue(verified!!.sasCode.length == 6)

        // PO Item 3: SAS code depends on all three components (certSha256, clientNonce, serverNonce)
        val sasDiffCert = AgentLink.PairLink.computeSasCode(
            AgentLink.PairLink.deriveStep2Key(code, mitmCert, clientNonce, serverNonce), mitmCert, clientNonce, serverNonce)
        val sasDiffClientNonce = AgentLink.PairLink.computeSasCode(
            AgentLink.PairLink.deriveStep2Key(code, realCert, "11112222333344445555666677778888", serverNonce), realCert, "11112222333344445555666677778888", serverNonce)
        val sasDiffServerNonce = AgentLink.PairLink.computeSasCode(
            AgentLink.PairLink.deriveStep2Key(code, realCert, clientNonce, "99998888777766665555444433332222"), realCert, clientNonce, "99998888777766665555444433332222")
        assertTrue(verified.sasCode != sasDiffCert)
        assertTrue(verified.sasCode != sasDiffClientNonce)
        assertTrue(verified.sasCode != sasDiffServerNonce)

        // MITM certificate on the TLS socket (even if replaying the real server's proof or lying about reportedFingerprint) is rejected
        assertNull(AgentLink.PairLink.verifyServerExchange(code, mitmCert, clientNonce, serverNonce, serverProof, mitmCert))
        assertNull(AgentLink.PairLink.verifyServerExchange(code, mitmCert, clientNonce, serverNonce, serverProof, realCert))
        // Wrong manual code is rejected
        assertNull(AgentLink.PairLink.verifyServerExchange("WXYZ6789", realCert, clientNonce, serverNonce, serverProof, realCert))
    }

    @Test
    fun pairingUsesLocalPhoneBoxSchemeAndRejectsExternalGitHubPagesUrls() {
        val fp = "ab12cd34" + "ef".repeat(28)
        val code = "A1b2C3d4E5f6G7h8"

        val localUri = Uri.parse("phonebox://pair?v=1&pc=MacBook&fp=$fp&port=8766&h=192.168.1.20,10.0.2.2&c=$code")
        val parsed = AgentLink.PairLink.parse(localUri)
        assertNotNull(parsed)
        assertFalse(localUri.toString().contains("ersinkoc.github.io"))

        val externalUri = Uri.parse("https://ersinkoc.github.io/phonebox/pair/#v=1&pc=MacBook&fp=$fp&port=8766&h=192.168.1.20&c=$code")
        assertNull(AgentLink.PairLink.parse(externalUri))
    }
}
