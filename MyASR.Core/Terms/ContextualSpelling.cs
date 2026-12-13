using System.Text.RegularExpressions;

namespace MyASR.Terms;

/// <summary>Only promote ambiguous readings with local domain evidence. Never retain a previous dictation.</summary>
public sealed class ContextualSpelling
{
    private static readonly Regex Tech = Pattern(@"установ\w*|постав\w*|настрой\w*|настроить|обнов\w*|запуст\w*|запуск\w*|скача\w*|код\w*|скрипт\w*|пакет\w*|программ\w*|язык\w*|сборк\w*|проект\w*|верс\w*|сервер\w*|баз\w*|интерфейс\w*|приложен\w*|подключ\w*|библиотек\w*|фреймворк\w*|документац\w*|разработ\w*|компилятор\w*|тест\w*|кластер\w*|топик\w*|брокер\w*|очеред\w*|репозитор\w*|контейнер\w*|коммит\w*|кэш\w*|кеш\w*|конфигурац\w*|api|sdk|ide|ios|android|asp|linux|windows|git|docker|python|postgresql|apache");
    private static readonly Regex Bank = Pattern(@"плат[её]ж\w*|перевод\w*|отправ\w*|банк\w*|банковск\w*|реквизит\w*|транзакци\w*|ибан|iban|bic|mt\d+");
    private static readonly Regex Ordinary = Pattern(@"зоопарк\w*|зме\w*|рептили\w*|животн\w*|террариум\w*|полз\w*|салат\w*|овощ\w*|грядк\w*|огород\w*|писател\w*|роман\w*|книг\w*|франц\w*|т[еэ]йлор|джонатан|певиц\w*|песн\w*|по[её]т|концерт\w*");
    internal static readonly Regex Sensitive = new(@"https?://\S+|\S+@\S+|\S*[/\\_]\S+|`[^`]*`|\b\w*\d\w*\b|\b(?:не|нет|ни|нельзя|без|никогда|один|одна|два|две|три|четыре|пять|шесть|семь|восемь|девять|десять|сто|тысяч\w*|миллион\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static Regex Pattern(string value) => new(@"\b(?:" + value + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly TermReplacer replacer;
    private readonly HashSet<string> explicitAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> conditional = new(StringComparer.Ordinal);
    private readonly HashSet<string> guarded = new(StringComparer.Ordinal);

    public ContextualSpelling(TermDictionary terms)
    {
        replacer = new TermReplacer(terms);
        var configured = terms.Entries.ToDictionary(e => e.Canonical, StringComparer.OrdinalIgnoreCase);
        var builtin = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin()).Entries
            .ToDictionary(e => e.Canonical, StringComparer.OrdinalIgnoreCase);
        foreach (var item in terms.Entries)
            if (!builtin.TryGetValue(item.Canonical, out var original) || !original.Aliases.SequenceEqual(item.Aliases))
                foreach (var alias in item.Aliases) explicitAliases.Add(TermMatcher.Normalize(alias));
        void Add(string term, params string[] aliases)
        {
            if (!configured.TryGetValue(term, out var entry)) return;
            if (builtin.TryGetValue(term, out var original) && !original.Aliases.SequenceEqual(entry.Aliases)) return;
            foreach (var alias in aliases)
                if (!explicitAliases.Contains(TermMatcher.Normalize(alias)))
                    conditional[TermMatcher.Normalize(alias)] = entry.Canonical;
        }
        Add("Python", "питон", "питона", "питоне", "питоном", "питону");
        Add("Redis", "редис", "редиса", "редисе", "редисом");
        Add("Avalonia", "авалония", "авалонии", "авалонию", "авалони", "авалониа", "avaloni");
        Add("NuGet", "нюгет", "нугет", "ню гет", "ну гет", "nu get", "new get");
        Add("PostgreSQL", "постгресу", "постгреса", "постгресом", "постгресе", "постгрес кью эль", "postgres");
        Add("C#", "си шарп", "сишарп", "c sharp", "c-sharp", "csharp");
        Add("C++", "си плюс плюс", "си плюс-плюс");
        Add(".NET", "дот нет", "dot net", "dotnet");
        Add("Node.js", "node js", "ноджи эс", "ноуд джей эс");
        Add("TypeScript", "type script", "тайп скрипт");
        Add("JavaScript", "java script", "джава скрипт");
        Add("RabbitMQ", "rabbit mq", "рэббит эм кью");
        Add("PowerShell", "power shell", "пауэр шелл");
        Add("MongoDB", "монго диби", "mongo db");
        Add("MySQL", "my sql", "май эс кью эль");
        Add("SQL", "эс кью эль", "эс кью эл");
        Add("Kubernetes", "кубернетис", "кубернетиз", "кубернетеса");
        Add("Docker", "докера", "докере", "докером");
        Add("GitHub", "гит хаб", "гитхаба", "гитхабе");
        Add("GitLab", "гит лаб");
        Add("Kafka", "кафка", "кафку", "кафке", "кафки");
        Add("SWIFT", "свифт", "свифта", "свифте");
        Add("Linux", "линукс", "линуксе");
        foreach (var alias in new[] { "кафка", "свифт", "докер", "монго", "вью", "гит", "реакт", "джава", "хельм" })
            guarded.Add(alias);
    }

    public string Apply(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        var source = text.Normalize();
        var normalized = TermMatcher.Normalize(source);
        var hits = TermMatcher.Match(normalized, conditional);
        var protectedParts = Sensitive.Matches(source).Cast<Match>().ToArray();
        bool Protected(int start, int length) => protectedParts.Any(m => m.Index < start + length && m.Index + m.Length > start);
        var edits = new List<(int Start, int Length, string Text)>();
        // Only explicit canonical spellings or locally disambiguated mentions can guide another sentence.
        var established = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (start, length, term) in hits)
        {
            var evidence = Evidence(source, start, length);
            if (!evidence.Ordinary && (evidence.Technical || term == "SWIFT" && evidence.Bank))
                established.Add(term);
        }
        foreach (var (start, length, term) in hits)
        {
            var key = normalized.Substring(start, length);
            if (Protected(start, length) && !(key == "дот нет" && !protectedParts.Any(m => m.Index <= start && m.Index + m.Length > start))) continue;
            var (technical, bank, ordinary) = Evidence(source, start, length);
            var recurrent = established.Contains(term) && Regex.IsMatch(
                source[Math.Max(0, start - 32)..Math.Min(source.Length, start + length + 32)],
                @"(?i)\b(снова|опять|также|теперь|повторно|затем)\b");
            if (ordinary || !(technical || term == "SWIFT" && bank || recurrent)) continue;
            edits.Add((start, length, term == "SWIFT" && !bank ? "Swift" : term));
        }
        // Apply both kinds of substitutions against original offsets, once. Do not re-interpret user aliases.
        return replacer.Apply(source, (start, length, target) =>
        {
            var key = normalized.Substring(start, length);
            if (Protected(start, length)) return false;
            if (edits.Any(e => e.Start < start + length && e.Start + e.Length > start)) return false;
            if (explicitAliases.Contains(key) || !guarded.Contains(key) && key != "swift") return true;
            var (technical, bank, ordinary) = Evidence(source, start, length);
            return !ordinary && (target == "SWIFT" ? bank : technical);
        }, edits);
    }

    private static (bool Technical, bool Bank, bool Ordinary) Evidence(string text, int at, int length)
    {
        int left = at, right = at + length;
        while (left > 0 && at - left < 85 && !IsStop(text[left - 1])) left--;
        while (right < text.Length && right - at - length < 85 && !IsStop(text[right])) right++;
        var nearby = text[left..at] + " " + text[(at + length)..right];
        return (Tech.IsMatch(nearby), Bank.IsMatch(nearby), Ordinary.IsMatch(nearby));
    }
    internal static bool InDomain(string source) => (Tech.IsMatch(source) || Bank.IsMatch(source)) && !Ordinary.IsMatch(source);
    private static bool IsStop(char c) => c is '.' or '?' or '!' or '\n' or ';';
}
