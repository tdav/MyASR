using System.IO;
using MyASR.Terms;

namespace MyASR.Tests.Terms;

public class TermDictionaryStoreTests
{
    private const string Builtin = "CLOB | клоб\nMT103";

    private static string NewPath() =>
        Path.Combine(Path.GetTempPath(), "MyASR.Tests", Guid.NewGuid().ToString("N"), "terms.txt");

    private static void Cleanup(string path)
    {
        try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch (IOException) { }
    }

    [Test]
    public async Task Store_CreatesTemplateWhenMissing()
    {
        var path = NewPath();
        try
        {
            var store = new TermDictionaryStore(() => Builtin, path);

            await Assert.That(File.Exists(path)).IsTrue();
            await Assert.That(store.Current.Entries.Select(e => e.Canonical).ToArray()).IsEquivalentTo(new[] { "CLOB", "MT103" });
        }
        finally { Cleanup(path); }
    }

    [Test]
    public async Task Store_ReloadsAfterFileChange()
    {
        var path = NewPath();
        try
        {
            var store = new TermDictionaryStore(() => Builtin, path);
            _ = store.Current;

            File.WriteAllText(path, "SWIFT | свифт\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

            await Assert.That(store.Current.Entries.Select(e => e.Canonical).ToArray())
                .IsEquivalentTo(new[] { "CLOB", "MT103", "SWIFT" });
        }
        finally { Cleanup(path); }
    }

    [Test]
    public async Task Store_LockedAtFirstRead_PicksUpUserTermsAfterRelease()
    {
        var path = NewPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "SWIFT | свифт\n");
            var store = new TermDictionaryStore(() => Builtin, path);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.That(store.Current.Entries.Select(e => e.Canonical).ToArray())
                    .IsEquivalentTo(new[] { "CLOB", "MT103" });
            }

            await Assert.That(store.Current.Entries.Any(e => e.Canonical == "SWIFT")).IsTrue();
        }
        finally { Cleanup(path); }
    }

    [Test]
    public async Task Store_LockedOrBrokenFile_KeepsPreviousDictionary()
    {
        var path = NewPath();
        try
        {
            var store = new TermDictionaryStore(() => Builtin, path);
            var before = store.Current;

            File.WriteAllText(path, "SWIFT\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var during = store.Current;
                await Assert.That(during).IsSameReferenceAs(before);
            }

            // Once the lock is released the change is picked up.
            await Assert.That(store.Current.Entries.Any(e => e.Canonical == "SWIFT")).IsTrue();
        }
        finally { Cleanup(path); }
    }
}
