using AcidBoy.Online;

namespace AcidBoy.Mobile.Game.Online;

/// <summary>
/// Browser sign-in on a phone: the system's web authenticator (a Custom Tab on Android, an authentication session on
/// iOS) shows the server's sign-in page, which sends the code back to <see cref="OnlineProtocol.AppRedirectUri"/>.
/// Servers newer than 1.0.0 accept that redirect; PKCE keeps the code useless to any other app.
/// </summary>
internal sealed class WebAuthBrowser : IOAuthBrowser
{
    public async Task<OAuthCode> SignInAsync(Uri server, string provider, CancellationToken ct)
    {
        var request = new OAuthRequest();
        var options = new WebAuthenticatorOptions
        {
            Url = request.StartUri(server, provider, OnlineProtocol.AppRedirectUri),
            CallbackUrl = new Uri(OnlineProtocol.AppRedirectUri),
        };
        WebAuthenticatorResult result;
        try
        {
            result = await MainThread.InvokeOnMainThreadAsync(() => WebAuthenticator.Default.AuthenticateAsync(options)).WaitAsync(ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Sign-in canceled"); // the player closed the browser
        }
        if (result.Properties.GetValueOrDefault("state") != request.State)
            throw new InvalidOperationException("The sign-in answer was not for this request; try again.");
        string code = result.Properties.GetValueOrDefault("code") ?? throw new InvalidOperationException("The server did not return a sign-in code.");
        return new OAuthCode(code, request.Verifier);
    }
}
