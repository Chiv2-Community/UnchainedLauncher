using System.Net;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Launch;

public class LocalAddressDetectorTests {
    [Fact]
    public void PrefersUsableDefaultGatewayAddressOverOtherInterfaces() {
        var candidates = new[] {
            (IPAddress.Parse("172.17.0.1"), false),
            (IPAddress.Parse("192.168.1.50"), true),
            (IPAddress.Loopback, true),
            (IPAddress.IPv6Loopback, true)
        };
        Assert.Equal(IPAddress.Parse("192.168.1.50"), LocalAddressDetector.Select(candidates));
    }

    [Fact]
    public void FallsBackToAnActiveIpv4OrLoopbackWithoutGateway() {
        Assert.Equal(IPAddress.Parse("10.0.0.2"), LocalAddressDetector.Select([(IPAddress.Parse("10.0.0.2"), false)]));
        Assert.Equal(IPAddress.Loopback, LocalAddressDetector.Select([
            (IPAddress.Any, true), (IPAddress.Parse("169.254.1.2"), true), (IPAddress.IPv6Any, true)
        ]));
        Assert.Equal(IPAddress.Loopback, LocalAddressDetector.Select([]));
    }

    [Fact]
    public void ExplicitOverrideIsNotReplacedAndClientDoesNotGetServerLocalIp() {
        var server = Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam", "--local-ip=192.168.50.10"]);
        Assert.Equal("192.168.50.10", Assert.IsType<ServerOptions>(server).ToLaunchOptions().ServerLaunchOptions.Single().LocalIp.IfNone(""));
        Assert.Contains("--local-ip 192.168.50.10", Assert.IsType<ServerOptions>(server).ToLaunchOptions().ServerLaunchOptions.Single().ToCLIArgs().Select(arg => arg.Rendered));
        var client = Parsed.Launch(["client", "--chivalry2-path", ".", "--platform", "Steam"]);
        Assert.IsType<ClientOptions>(client);
        Assert.True(client.ToLaunchOptions().ServerLaunchOptions.IsNone);
    }
}