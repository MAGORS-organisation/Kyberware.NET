package net.kyberware.sdk

/**
 * Deterministic evidence handed to [KyberwareClient.resolve] beyond what the SDK collects itself.
 *
 * A plain `resolve()` happens once per installation and its result is persisted. A call
 * that carries new evidence is a new question and goes to the server again, unless a
 * deterministic match is already stored. Without the attribution consent, the SDK does not send
 * the evidence, and the call is the same as a plain one.
 *
 * @property claimCode the six characters the user read off the interstitial page and typed in
 * (S3). Normalised like the server does: whitespace and hyphens removed, upper cased.
 * Never obtained from the clipboard and never transported over a custom URI scheme.
 * @property loginKey the login key that the website recorded on the click when the same user was signed in there (S2).
 * It is a secret of the account. Only your server makes it, as an HMAC with a secret key that is in no app and on no page,
 * and gives it only to the person who is signed in. A plain hash of an e-mail address or of a user number is not sufficient,
 * because each person can calculate it. This person can then connect an installation of the account with a different link.
 * The control plane cannot check this.
 */
public class ResolveOptions @JvmOverloads constructor(
    public val claimCode: String? = null,
    public val loginKey: String? = null,
) {
    /** Whether this call carries evidence beyond what the SDK gathers on its own. */
    public val hasExplicitEvidence: Boolean
        get() = !claimCode.isNullOrBlank() || !loginKey.isNullOrBlank()

    override fun toString(): String =
        "ResolveOptions(claimCode=${if (claimCode == null) "null" else "<redacted>"}, " +
            "loginKey=${if (loginKey == null) "null" else "<redacted>"})"

    public companion object {
        /** No extra evidence. */
        @JvmField
        public val NONE: ResolveOptions = ResolveOptions()

        /** Evidence for the claim code path. */
        @JvmStatic
        public fun claimCode(code: String): ResolveOptions = ResolveOptions(claimCode = code)

        /** Evidence for the login reconciliation path. The key is a secret from your server, see [ResolveOptions.loginKey]. */
        @JvmStatic
        public fun loginKey(key: String): ResolveOptions = ResolveOptions(loginKey = key)
    }
}
