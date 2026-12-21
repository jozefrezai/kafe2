using System.Diagnostics;
using System.Text.Json;

static class OwnerBrowser
{
    // Local fixture transport. Cookies stay in TestServer's signed-in HttpClient.
    public static async Task Run(HttpClient client, int width, string role)
    {
        var start = new ProcessStartInfo("node", $"tests/Kafe2.Step06Owner/owner-ui.cjs {width} {role}")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            UseShellExecute = false, CreateNoWindow = true
        };
        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            while (await process.StandardOutput.ReadLineAsync(limit.Token) is { } line)
            {
                using var json = JsonDocument.Parse(line);
                var request = json.RootElement;
                var path = request.GetProperty("path").GetString()!;
                if (!path.StartsWith('/') || path.Contains("//") || path.Contains('\\')) throw new InvalidDataException();
                using var response = request.GetProperty("method").GetString() == "GET"
                    ? await client.GetAsync(path, limit.Token)
                    : await client.PostAsync(path, new StringContent(request.GetProperty("body").GetString()!,
                        System.Text.Encoding.UTF8, "application/json"), limit.Token);
                var result = new { status = (int)response.StatusCode, type = response.Content.Headers.ContentType?.ToString(),
                    body = Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(limit.Token)),
                    csp = response.Headers.TryGetValues("Content-Security-Policy", out var values) ? values.First() : null };
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(result));
            }
            await process.WaitForExitAsync(limit.Token);
            if (process.ExitCode != 0) throw new InvalidOperationException("Browser test failed");
            Console.WriteLine($"Completed Chrome TestServer bridge {role} {width}px");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
