package consumer;

import android.content.Context;
import android.content.Intent;
import net.kyberware.sdk.AppLinkOpen;
import net.kyberware.sdk.DeepLinkAllowlist;
import net.kyberware.sdk.DeferredLink;
import net.kyberware.sdk.Kyberware;
import net.kyberware.sdk.KyberwareCallback;
import net.kyberware.sdk.KyberwareClient;
import net.kyberware.sdk.KyberwareConfig;
import net.kyberware.sdk.KyberwareConsent;
import net.kyberware.sdk.KyberwareEvent;
import net.kyberware.sdk.KyberwareEventType;
import net.kyberware.sdk.KyberwareException;
import net.kyberware.sdk.KyberwareLogLevel;
import net.kyberware.sdk.MatchType;
import net.kyberware.sdk.ProblemDocument;
import net.kyberware.sdk.ResolveOptions;

import java.util.Collections;

/** The part of the public API that has a form of its own in Java: static calls, and calls without the optional parameters. */
final class JavaConsumer {
    static void use(Context context, Intent intent) {
        KyberwareConfig config = KyberwareConfig.builder("https://go.example.com", "kybsdk_x")
            .linkHosts(Collections.singleton("go.example.com"))
            .consent(KyberwareConsent.denied())
            .logLevel(KyberwareLogLevel.INFO)
            .build();
        KyberwareClient client = Kyberware.initialize(context, config);
        String id = Kyberware.isInitialized() ? Kyberware.getInstallId() : Kyberware.VERSION;
        Kyberware.setConsent(id.isEmpty() ? KyberwareConsent.analyticsOnly() : KyberwareConsent.granted());

        KyberwareCallback<DeferredLink> callback = new KyberwareCallback<>() {
            @Override
            public void onSuccess(DeferredLink link) {
                MatchType type = link.isDeterministic() ? link.getMatchType() : DeferredLink.none().getMatchType();
                assert type != MatchType.fromWireName("none");
            }

            @Override
            public void onFailure(KyberwareException error) {
                String code = error.isRetriable() ? ProblemDocument.codeOf(null) : ProblemDocument.CODE_RATE_LIMITED;
                assert code != null;
            }
        };
        Kyberware.resolve(callback);
        Kyberware.resolve(ResolveOptions.NONE, callback);
        Kyberware.getShared().resolve(callback);
        client.resolve(ResolveOptions.claimCode("ACDEFG"), callback);
        client.resolve(ResolveOptions.loginKey("hash"), callback);
        client.resolve(new ResolveOptions("ACDEFG"), callback);
        AppLinkOpen open = Kyberware.handleIntent(intent);
        if (open != null) {
            Kyberware.resolveLink(open, callback);
            DeepLinkAllowlist.builder().host("go.example.com").pathPrefix("/").build().parse(open.getUrl());
        }

        Kyberware.track(KyberwareEvent.firstOpen());
        Kyberware.track(KyberwareEvent.session());
        Kyberware.track(KyberwareEvent.linkOpen("https://go.example.com/x"));
        Kyberware.track(KyberwareEvent.conversion("purchase"));
        Kyberware.track(KyberwareEvent.conversion("purchase", 24.9, "EUR"));
        Kyberware.track(KyberwareEvent.custom("x"));
        KyberwareEventType type = KyberwareEventType.fromWireName("custom");
        assert type == KyberwareEventType.CUSTOM;
        Kyberware.flush();
        Kyberware.deleteLocalData(context);
    }

    /** The name from before 1.0.0-b1. It works until the next major version. */
    @SuppressWarnings("deprecation")
    static void useDeprecated(KyberwareEvent event) {
        Kyberware.trackEvent(event);
    }
}
