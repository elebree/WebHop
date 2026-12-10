using System.Net;
using Yarp.ReverseProxy.Forwarder;
using WebHop.Core;

namespace WebHop.Gateway
{
    /// <summary>
    /// Preserves the original Host and adds the forwarding and WebHop tracking headers to requests, and in a Debug
    /// build the tracking headers to responses too. X-Forwarded-* are always overwritten, so origins can trust them.
    /// </summary>
    public sealed class WebHopTransformer(string originId) : HttpTransformer
    {
        public override async ValueTask TransformRequestAsync(
            HttpContext context, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken ct)
        {
            await base.TransformRequestAsync(context, proxyRequest, destinationPrefix, ct);

            proxyRequest.Headers.Host = context.Request.Host.Value;

            var remoteIp = context.Connection.RemoteIpAddress;
            if (remoteIp is { IsIPv4MappedToIPv6: true })
                remoteIp = remoteIp.MapToIPv4();

            // The port is unknown (0) when a proxy in front named the client (TrustedProxies): the address alone then
            var port = context.Connection.RemotePort;
            SetHeader(proxyRequest, Headers.XForwardedFor,
                remoteIp is null ? null : port == 0 ? remoteIp.ToString() : new IPEndPoint(remoteIp, port).ToString());
            SetHeader(proxyRequest, Headers.XForwardedProto, context.Request.Scheme);
            SetHeader(proxyRequest, Headers.XForwardedHost, context.Request.Host.Value);
            SetHeader(proxyRequest, Headers.XWebhopOriginId, originId);
            SetHeader(proxyRequest, Headers.XWebhopRequestId, context.TraceIdentifier);
        }

#if DEBUG
        // In a Debug build visitors see which origin answered, and the request id in the logs. A Release build leaves
        // them out, so that responses give away neither the gateway nor its origins' ids.
        public override async ValueTask<bool> TransformResponseAsync(
            HttpContext context, HttpResponseMessage? proxyResponse, CancellationToken ct)
        {
            var result = await base.TransformResponseAsync(context, proxyResponse, ct);
            context.Response.Headers[Headers.XWebhopOriginId] = originId;
            context.Response.Headers[Headers.XWebhopRequestId] = context.TraceIdentifier;
            return result;
        }
#endif

        private static void SetHeader(HttpRequestMessage request, string name, string? value)
        {
            request.Headers.Remove(name);
            if (value is not null)
                request.Headers.TryAddWithoutValidation(name, value);
        }
    }
}
