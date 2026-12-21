using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Kafe2.Web.Api;

internal sealed class MainOperationalModelHost : IDisposable
{
    private readonly Process process;
    internal HttpClient Client { get; }

    private MainOperationalModelHost(Process process, int port)
    {
        this.process = process;
        Client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(8)
        };
    }

    internal static async Task<MainOperationalModelHost> StartAsync(string database)
    {
        if (!OperatingSystem.IsWindows() ||
            !Regex.IsMatch(database, @"\AKafe2_Demo_[a-f0-9]{12}\z") ||
            database != Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"))
            throw new InvalidOperationException("The main-host check requires the independent LocalDB probe clone.");

        var busy = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(x => x.Port).ToHashSet();
        var port = new[] { 5200, 5197, 5191, 5190, 5192 }.FirstOrDefault(p => !busy.Contains(p));
        if (port == 0) throw new InvalidOperationException("No dedicated loopback test port is available.");
        var web = typeof(RestaurantPrivateV1).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(web)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(web);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "V3LocalProbe";
        start.Environment["DOTNET_ENVIRONMENT"] = "V3LocalProbe";
        start.Environment["KAFE2_WEB_SANDBOX"] = database;
        start.Environment["KAFE2_V3_WEB_LOCALDB"] = database;
        start.Environment["KAFE2_PHASE10_WEB_DATABASE"] = database;
        start.Environment["KAFE2_PHASE10_WEB_ACCEPTANCE"] = "1";
        start.Environment["KAFE2_WEB_PREVIEW_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var host = new MainOperationalModelHost(Process.Start(start) ??
            throw new InvalidOperationException("The dedicated main host did not start."), port);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!host.process.HasExited)
            {
                try
                {
                    using var reply = await host.Client.GetAsync("/api/v1/cities", timeout.Token);
                    if (reply.StatusCode == HttpStatusCode.OK && !host.process.HasExited) return host;
                }
                catch (HttpRequestException) when (!timeout.IsCancellationRequested) { }
                await Task.Delay(150, timeout.Token);
            }
            throw new InvalidOperationException("The dedicated main host did not reach readiness.");
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Client.Dispose();
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
        }
        finally { process.Dispose(); }
    }
}
