using Kafe2.Web;

// File comparison only. Never start the supplied application or read its settings.
internal static class StagePackage
{
    private const string Marker = "Kafe2.AnonymousPreview";
    private static IEnumerable<(string Relative, string Reference)> Expected()
    {
        yield return ("Kafe2.Web.dll", typeof(GoogleMapMarketGate).Assembly.Location);
        foreach (var file in new[] { "index.html", "ui13-enter.html", "ui13-organization.html", "ui13-customer.html" })
            yield return (Path.Combine("wwwroot", file), Path.Combine("src", "Kafe2.Web", "wwwroot", file));
    }

    internal static void Verify(string root)
    {
        if (Directory.EnumerateFileSystemEntries(root).Any(p =>
            string.Equals(Path.GetFileName(p), Marker, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Anonymous preview marker present.");
        foreach (var (relative, reference) in Expected())
        {
            var path = Path.Combine(root, relative);
            var expected = File.ReadAllBytes(reference);
            if (expected.Length == 0 || !File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(expected))
                throw new InvalidDataException("Missing or mismatched stage file: " + relative);
        }
    }

    internal static void CheckSyntheticCases()
    {
        var temp = Directory.CreateTempSubdirectory("kafe2-stage-check-");
        var root = temp.FullName;
        void Reject()
        {
            try { Verify(root); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid synthetic package was accepted.");
        }
        try
        {
            temp.CreateSubdirectory("wwwroot");
            foreach (var (relative, reference) in Expected())
                File.Copy(reference, Path.Combine(root, relative));
            Verify(root);
            var marker = Path.Combine(root, Marker);
            File.WriteAllText(marker, "");
            Reject();
            File.Delete(marker);
            foreach (var (relative, reference) in Expected())
            {
                var path = Path.Combine(root, relative);
                File.Delete(path);
                Reject();
                var altered = File.ReadAllBytes(reference);
                altered[^1] ^= 1;
                File.WriteAllBytes(path, altered);
                Reject();
                File.Copy(reference, path, overwrite: true);
            }
            Verify(root);
            Console.WriteLine("PASS synthetic stage preflight: clean, marked, missing and altered files");
        }
        finally { temp.Delete(recursive: true); }
    }
}
