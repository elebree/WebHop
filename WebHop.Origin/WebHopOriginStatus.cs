namespace WebHop.Origin
{
    public enum WebHopConnectionState
    {
        /// <summary>No tunnel has been opened yet.</summary>
        Connecting,

        /// <summary>At least one tunnel is open; the app is reachable through the gateway.</summary>
        Online,

        /// <summary>The gateway cannot be reached; retrying.</summary>
        Offline,

        /// <summary>The gateway rejected the token: bad, expired or revoked; retrying.</summary>
        Unauthorized,

        /// <summary>The gateway refused the token on the host the app connects to; retrying.</summary>
        Forbidden,

        /// <summary>Another process serves the same origin id with a token for something else; retrying.</summary>
        Conflict,
    }

    /// <summary>How far <see cref="WebHopServerOptions.WarmUpCertificates"/> got.</summary>
    public enum WebHopWarmUpState
    {
        /// <summary>Not asked for, or nothing to do: no hub, or no name the token serves exactly over https.</summary>
        None,

        /// <summary>Requesting the gateway's status on each name, while the web server may be getting its certificate.</summary>
        Running,

        /// <summary>Every name answered with the gateway's status, over a certificate this machine trusts.</summary>
        Ready,

        /// <summary>A name didn't: <see cref="WebHopOriginStatus.WarmUpError"/> says which and why.</summary>
        Failed,
    }

    /// <summary>Snapshot of the tunnels to the gateway.</summary>
    /// <param name="LastError">Why the last attempt to open a tunnel failed, while that is still relevant.</param>
    /// <param name="WarmUp">How far getting the certificates of the names served through a hub ready got.</param>
    /// <param name="WarmUpError">With <see cref="WebHopWarmUpState.Failed"/>, the first name that failed and why.</param>
    public sealed record WebHopOriginStatus(WebHopConnectionState State, int OpenTunnels, int MaxTunnels, string? LastError,
        WebHopWarmUpState WarmUp = WebHopWarmUpState.None, string? WarmUpError = null);
}
