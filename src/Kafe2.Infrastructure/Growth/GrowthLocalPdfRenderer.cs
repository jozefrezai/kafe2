using System.Diagnostics;
using System.Text;
using Kafe2.Application.Growth;

namespace Kafe2.Infrastructure.Growth;

/// <summary>Optional local PDF rendering using an installed Chromium browser with a separate throwaway profile.
/// This helper takes only already authorized aggregates; it is not exposed as an endpoint.</summary>
public static class GrowthLocalPdfRenderer
{
    public static async Task<byte[]> RenderAsync(IReadOnlyList<BranchExportLine> lines,CancellationToken ct=default)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Local PDF renderer needs Windows.");
        var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var chrome=Path.Combine(root,"Google","Chrome","Application","chrome.exe");
        var exe=File.Exists(chrome)?chrome:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Microsoft","Edge","Application","msedge.exe");
        if(!File.Exists(exe)||File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The installed local PDF renderer is unavailable.");
        var tempRoot=Path.GetFullPath(Path.GetTempPath());
        var scratch=Directory.CreateTempSubdirectory("kafe2-report-");
        var source=Path.Combine(scratch.FullName,"report.html");
        var target=Path.Combine(scratch.FullName,"report.pdf");
        Process? process=null;
        try
        {
            var html=GrowthReportExport.PrintHtml(lines).Replace("<meta charset=\"utf-8\">",
                "<meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:\">",StringComparison.Ordinal);
            await File.WriteAllTextAsync(source,html,new UTF8Encoding(false),ct);
            var options=new ProcessStartInfo(exe) {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=scratch.FullName};
            foreach(var value in new[]{"--headless=new","--disable-gpu","--disable-extensions","--disable-background-networking",
                "--disable-default-apps","--disable-component-update","--no-first-run","--no-default-browser-check",
                "--host-resolver-rules=MAP * ~NOTFOUND","--no-pdf-header-footer",
                "--user-data-dir="+Path.Combine(scratch.FullName,"profile"),"--print-to-pdf="+target,new Uri(source).AbsoluteUri})
                options.ArgumentList.Add(value);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            process=Process.Start(options)??throw new InvalidOperationException("Local PDF renderer did not start.");
            while(!File.Exists(target))
            {
                if(process.HasExited&&process.ExitCode!=0)
                    throw new InvalidOperationException($"Local PDF renderer exited with code {process.ExitCode}.");
                await Task.Delay(TimeSpan.FromMilliseconds(150),timeout.Token);
            }
            await process.WaitForExitAsync(timeout.Token);
            if(process.ExitCode!=0||!File.Exists(target)||new FileInfo(target).Length is <512 or >20000000)
                throw new InvalidOperationException("Local PDF renderer did not produce a usable file.");
            var pdf=await File.ReadAllBytesAsync(target,ct);
            if(!pdf.AsSpan(0,5).SequenceEqual("%PDF-"u8)||
                Encoding.ASCII.GetString(pdf.AsSpan(Math.Max(0,pdf.Length-64))).IndexOf("%%EOF",StringComparison.Ordinal)<0)
                throw new InvalidOperationException("The rendered file is not a complete PDF.");
            return pdf;
        }
        finally
        {
            if(process is not null)
            {
                if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
                process.Dispose();
            }
            // Only remove the exact directory created above; do not follow a junction or touch a user browser profile.
            var expected=Path.GetFullPath(scratch.FullName);
            if(!expected.StartsWith(Path.TrimEndingDirectorySeparator(tempRoot)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                !Path.GetFileName(expected).StartsWith("kafe2-report-",StringComparison.Ordinal)||
                (File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("Unsafe temporary report directory.");
            foreach(var path in new[]{source,target})
                if(File.Exists(path))File.Delete(path);
            Directory.Delete(expected,true);
        }
    }
}

