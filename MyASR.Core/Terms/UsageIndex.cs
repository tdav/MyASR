using Microsoft.Data.Sqlite;

namespace MyASR.Terms;

internal sealed class UsageIndex : IDisposable
{
    private readonly SqliteConnection db;
    private readonly SqliteCommand form, phrase, link;
    public UsageIndex(string path)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        try
        {
            db.Open();
            form = Prepare("SELECT lemma FROM forms WHERE form=$x ORDER BY source='UD' DESC LIMIT 1");
            phrase = Prepare("SELECT n FROM phrases WHERE words=$x");
            link = Prepare("SELECT SUM(n) FROM links WHERE head=$x AND dependent=$y", true);
        }
        catch { db.Dispose(); throw; }
    }

    private SqliteCommand Prepare(string sql, bool two = false)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.Add("$x", SqliteType.Text);
        if (two) cmd.Parameters.Add("$y", SqliteType.Text);
        cmd.Prepare();
        return cmd;
    }
    private static object? Query(SqliteCommand cmd, string x, string? y = null)
    {
        cmd.Parameters[0].Value = x;
        if (y != null) cmd.Parameters[1].Value = y;
        return cmd.ExecuteScalar();
    }
    private string? Lemma(string word) => Query(form, word) as string;
    private static double Weight(object? count) => count is long n ? Math.Log(1 + n) : 0;

    // Score only n-grams crossing the disputed word. Unlisted words remain eligible.
    internal double Score(string[] words, int index)
    {
        var lemma = Lemma(words[index]);
        var score = lemma != null ? 0.32 : 0;
        for (var size = 2; size <= 5; size++)
            for (var start = Math.Max(0, index - size + 1); start <= index && start + size <= words.Length; start++)
                score += 0.18 * Weight(Query(phrase, string.Join(" ", words, start, size)));
        if (lemma != null)
            for (int i = Math.Max(index - 2, 0); i <= Math.Min(index + 2, words.Length - 1); i++)
                if (i != index && Lemma(words[i]) is { } other)
                    score += 0.08 * (Weight(Query(link, lemma, other)) + Weight(Query(link, other, lemma)));
        return Math.Min(1.5, score);
    }
    public void Dispose()
    {
        form.Dispose(); phrase.Dispose(); link.Dispose(); db.Dispose();
    }
}
