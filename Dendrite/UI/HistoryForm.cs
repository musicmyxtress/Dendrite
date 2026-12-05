using Dendrite.Audio;
using Dendrite.Speech;

namespace Dendrite.UI;

/// <summary>
/// The history: every version of one branch, version 0 first, each line
/// naming what made it ("0. bell.wav", "1. Blur, amount 20"). Like Places,
/// each version plays as you arrow onto it, so you can walk back through
/// what you did by ear. Left and Right move between branches.
///
/// Enter chooses the version. The caller decides what that means: the
/// newest version of a branch is just gone to; any older one becomes
/// version 0 of a new branch, so you can try something different from
/// there and keep everything you'd already done.
///
/// List items carry their whole text, so the screen reader reads them;
/// the program's own speech is kept for which branch you're in.
/// </summary>
public sealed class HistoryForm : Form
{
    private readonly SpeechManager _speech;
    private readonly Session _session;
    private readonly PreviewPlayer _preview = new();
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private int _branchAt;          // index into _session.Branches of the branch shown
    private bool _refreshing;       // filling the list: don't play what gets selected

    /// <summary>The branch and version chosen with Enter; null if the window was closed without one.</summary>
    public Branch? ChosenBranch { get; private set; }
    public int ChosenIndex { get; private set; }

    public HistoryForm(Session session, SpeechManager speech)
    {
        _session = session;
        _speech = speech;
        Text = "History - Dendrite";
        Width = 560;
        Height = 420;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        KeyPreview = true;
        Controls.Add(_list);

        _list.SelectedIndexChanged += (_, _) => { if (!_refreshing) PlaySelected(); };

        var branches = session.Branches;
        _branchAt = Math.Max(0, IndexOf(session.CurrentBranch));
        Fill(session.CurrentIndex);

        Shown += (_, _) =>
        {
            _list.Focus();
            var b = ShownBranch;
            var more = branches.Count > 1 ? $" {branches.Count} branches; Left and Right move between them." : "";
            Say($"History. {b.Words}.{more} Enter on an older version starts a new branch from it. F1 for keys.");
        };
    }

    private Branch ShownBranch => _session.Branches[_branchAt];

    private int IndexOf(Branch? b)
    {
        for (var i = 0; i < _session.Branches.Count; i++)
            if (ReferenceEquals(_session.Branches[i], b)) return i;
        return -1;
    }

    private void Say(string text) => _speech.Speak(text, true);

    private void Fill(int select)
    {
        var b = ShownBranch;
        _refreshing = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var v in b.All) _list.Items.Add(v.HistoryLine);
        _list.EndUpdate();
        _list.AccessibleName = b.Words;
        _list.SelectedIndex = Math.Clamp(select, 0, b.All.Count - 1);
        _refreshing = false;
    }

    private void PlaySelected()
    {
        if (_list.SelectedIndex < 0) return;
        try { _preview.Play(ShownBranch.All[_list.SelectedIndex].Path); }
        catch (Exception ex) { Say("Can't play that version: " + ex.Message); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Enter: Choose(); return true;
            case Keys.Escape: DialogResult = DialogResult.Cancel; Close(); return true;
            case Keys.Space:
                if (_preview.Playing) _preview.Stop(); else PlaySelected();
                return true;
            case Keys.Left: ChangeBranch(-1); return true;
            case Keys.Right: ChangeBranch(1); return true;
            case Keys.F1: ShowKeys(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>
    /// Shows the previous or next branch, landing on its newest version, and
    /// says which branch it is and where it grew from. The landing version
    /// isn't played: the list item is read, and Space plays it.
    /// </summary>
    private void ChangeBranch(int step)
    {
        var count = _session.Branches.Count;
        if (count == 1) { Say("Only one branch."); return; }
        var to = _branchAt + step;
        if (to < 0 || to >= count) { Say(step < 0 ? "First branch." : "Last branch."); return; }
        _preview.Stop();
        _branchAt = to;
        Fill(ShownBranch.All.Count - 1);
        Say($"{ShownBranch.Words}. {ShownBranch.Newest.HistoryLine}");
    }

    private void Choose()
    {
        if (_list.SelectedIndex < 0) return;
        ChosenBranch = ShownBranch;
        ChosenIndex = _list.SelectedIndex;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void ShowKeys() => MessageBox.Show(this, string.Join(Environment.NewLine,
        "Up and Down: move through the versions of this branch; each one plays as you land on it",
        "Space: play or stop the selected version",
        "Left and Right: the previous or next branch",
        "Enter on the newest version: go to it",
        "Enter on an older version: start a new branch from it. That version becomes the new branch's version 0, and nothing in the old branch is lost.",
        "Escape: close without changing anything"), "History keys");

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _preview.Dispose();
        base.OnFormClosed(e);
    }
}
