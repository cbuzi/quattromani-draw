using Avalonia.Threading;
using Quattromani.Core;
using Quattromani.Mcp;

namespace Quattromani.App;

/// <summary>One open document (a tab): its bus, its file and what the window remembers about it while another tab is in front.</summary>
sealed class DocSession
{
    public DocSession(string id, int seq, string untitledName, Func<DocSession, ISelectionService> selection)
    {
        Id = id;
        Seq = seq;
        UntitledName = untitledName;
        Bus = new CommandBus(new Document { TextEngine = Engine, ImageProbe = SceneRenderer.Probe, ImagePixels = SceneRenderer.Pixels });
        Files = new FileSession(Bus);
        Renderer = new SkiaDocumentRenderer(Bus);
        Selection = selection(this);
        SeenVersion = Bus.Version;
    }

    static readonly SkiaTextEngine Engine = new();

    public string Id { get; }
    /// <summary>Number of the session in this run of the app (names its backup file).</summary>
    public int Seq { get; }
    public string UntitledName { get; }
    public CommandBus Bus { get; }
    public FileSession Files { get; }
    public IDocumentRenderer Renderer { get; }
    public ISelectionService Selection { get; }

    public string Name => Files.CurrentPath is { } p ? Path.GetFileName(p) : UntitledName;
    /// <summary>A new document nobody touched: opening a file can take its place instead of adding a tab.</summary>
    public bool IsPristine => Files.CurrentPath == null && Bus.Version == 0;

    // Used by the window.
    public CanvasView.ViewState? View { get; set; } // zoom, scroll and selection while the tab is in the background; null = fit the page when it comes forward
    public long SeenVersion { get; set; }
    public HashSet<string> AiTouched { get; } = []; // objects whose last modification is by the agent
    public bool AgentActive { get; set; } // an agent drew here while the tab was in the background
    public long RecoveryVersion { get; set; } = -1;
}

/// <summary>The open documents. The window shows one at a time; MCP can address any of them.</summary>
sealed class Workspace : IWorkspace
{
    readonly object _gate = new();
    readonly List<DocSession> _sessions = [];
    DocSession _active = null!;
    int _seq, _untitled;

    /// <summary>The tab that is in front.</summary>
    public DocSession Active { get { lock (_gate) return _active; } }
    public IReadOnlyList<DocSession> Sessions { get { lock (_gate) return [.. _sessions]; } }
    public bool Contains(DocSession s) { lock (_gate) return _sessions.Contains(s); }
    public bool AnyDirty => Sessions.Any(s => s.Files.IsDirty);

    /// <summary>A document was added (any thread, outside the lock).</summary>
    public event Action<DocSession>? SessionAdded;
    public event Action<DocSession>? SessionRemoved;
    /// <summary>The active tab changed (any thread).</summary>
    public event Action? ActiveChanged;
    /// <summary>The list, the names, the modified state or the active tab changed (any thread).</summary>
    public event Action? TabsChanged;

    // The window answers for the selection, which lives in its canvas (any thread: it switches to the UI one).
    public Func<DocSession, IReadOnlyList<string>> GetSelection { get; set; } = _ => [];
    public Action<DocSession, IReadOnlyList<string>> SetSelection { get; set; } = (_, _) => { };

    public Workspace() => Activate(Create());

    DocSession Create()
    {
        DocSession s;
        lock (_gate)
        {
            _seq++;
            s = new DocSession($"d{_seq}", _seq, ++_untitled == 1 ? "Untitled" : $"Untitled {_untitled}",
                x => new SessionSelection(this, x));
            _sessions.Add(s);
        }
        s.Files.StateChanged += () => TabsChanged?.Invoke();
        SessionAdded?.Invoke(s);
        TabsChanged?.Invoke();
        return s;
    }

    public DocSession NewDocument()
    {
        var s = Create();
        Activate(s);
        return s;
    }

    public void Activate(DocSession s)
    {
        lock (_gate)
        {
            if (!_sessions.Contains(s)) return;
            if (_active == s) return;
            _active = s;
        }
        ActiveChanged?.Invoke();
        TabsChanged?.Invoke();
    }

    /// <summary>Removes a tab (the caller already asked what to do with the unsaved changes). Closing the last one leaves a new empty document.</summary>
    public void Remove(DocSession s)
    {
        bool wasActive, empty;
        lock (_gate)
        {
            var i = _sessions.IndexOf(s);
            if (i < 0) return;
            _sessions.RemoveAt(i);
            empty = _sessions.Count == 0;
            wasActive = _active == s;
            if (wasActive && !empty) _active = _sessions[Math.Min(i, _sessions.Count - 1)];
        }
        SessionRemoved?.Invoke(s);
        if (empty) Activate(Create());
        else if (wasActive) ActiveChanged?.Invoke();
        TabsChanged?.Invoke();
    }

    /// <summary>The document a file goes into: the active one if it is new and untouched, otherwise a new tab.</summary>
    DocSession Target(out bool created)
    {
        var current = Active;
        created = !current.IsPristine;
        return created ? Create() : current;
    }

    public DocSession OpenFile(string path)
    {
        var full = Path.GetFullPath(path);
        if (Sessions.FirstOrDefault(x => x.Files.CurrentPath is { } p && string.Equals(Path.GetFullPath(p), full, StringComparison.Ordinal)) is { } open)
        {
            Activate(open);
            return open;
        }
        var s = Target(out var created);
        try { s.Files.Open(path); }
        catch { if (created) Remove(s); throw; }
        Activate(s);
        return s;
    }

    public DocSession OpenRecovered(string recoveryFile, string? originalPath)
    {
        var s = Target(out var created);
        try { s.Files.Recover(recoveryFile, originalPath); }
        catch { if (created) Remove(s); throw; }
        Activate(s);
        return s;
    }

    // ---- IWorkspace (MCP) ----

    OpenDocument Describe(DocSession s) =>
        new(s.Id, s.Name, s.Files.CurrentPath, s.Files.IsDirty, s == Active, s.Bus, s.Files, s.Renderer, s.Selection);

    public IReadOnlyList<OpenDocument> List() => Sessions.Select(Describe).ToList();

    DocSession Find(string id) =>
        Sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new CommandException($"There is no open document '{id}'. Open documents: {string.Join(", ", Sessions.Select(s => $"{s.Id} ({s.Name})"))}. Call list_documents.");

    public OpenDocument Resolve(string? id) => Describe(string.IsNullOrWhiteSpace(id) ? Active : Find(id));

    public OpenDocument Activate(string id)
    {
        var s = Find(id);
        Activate(s);
        return Describe(s);
    }

    public OpenDocument New() => Describe(NewDocument());

    public OpenDocument Open(string path) => Describe(OpenFile(path));
}

/// <summary>Selection of a document for MCP: it lives in the canvas while the tab is in front, in the tab's saved view otherwise.</summary>
sealed class SessionSelection(Workspace workspace, DocSession session) : ISelectionService
{
    public IReadOnlyList<string> Get() => Dispatcher.UIThread.Invoke(() => workspace.GetSelection(session));
    public void Set(IReadOnlyList<string> ids) => Dispatcher.UIThread.Invoke(() => workspace.SetSelection(session, ids));
}
