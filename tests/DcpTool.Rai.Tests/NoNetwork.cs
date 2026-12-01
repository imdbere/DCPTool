using System.Net;
using System.Runtime.CompilerServices;

namespace DcpTool.Rai.Tests;

/// <summary>
/// Every upload to the real portal creates a real DCP at RAI. Tests give <see cref="RaiClient"/> a
/// <see cref="FakePortal"/>; should one forget, the client's own handler goes through this proxy, where
/// nothing listens, and the request fails at once instead of reaching RAI.
/// </summary>
internal static class NoNetwork
{
    public static readonly Uri DeadProxy = new("http://127.0.0.1:9/");

    [ModuleInitializer]
    internal static void Install() => HttpClient.DefaultProxy = new WebProxy(DeadProxy) { BypassProxyOnLocal = false };
}
