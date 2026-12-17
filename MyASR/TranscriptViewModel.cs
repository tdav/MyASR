using System.ComponentModel;

namespace MyASR;

public sealed class TranscriptViewModel : INotifyPropertyChanged
{
    private string history = "", draft = "";
    public bool Active { get; private set; }
    public string Text => history + draft;
    /// <summary>Последняя распознанная фраза; пустая строка, пока истории нет.</summary>
    public string LastLine => history.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
    public bool HasHistory => history.Length != 0;
    public bool HasText => HasHistory || draft.Length != 0;
    public string ClearLabel => Active ? "Очистить историю" : "Очистить";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public void Start() { Active = true; draft = ""; Refresh(); }
    public void Clear() { history = ""; Refresh(); }
    public void Preview(string text)
    {
        if (!Active) return;
        draft = text.Trim().ReplaceLineEndings(Environment.NewLine);
        Refresh();
    }

    public string Finish(string text = "")
    {
        if (!Active) return "";
        Active = false;
        draft = "";
        var line = text.Trim().ReplaceLineEndings(Environment.NewLine);
        if (line.Length > 0) history += line + Environment.NewLine;
        Refresh();
        return line;
    }
}
