using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Quicklight.Core;
using Quicklight.Core.Ai;
using Quicklight.Mcp;

namespace Quicklight.Siri;

/// <summary>
/// Owns the AI side of the app: the conversation store, the model session, the answer panel and the Siri-style app
/// window. The launcher, the tray, the Explorer menu and the selection overlays all go through <see cref="Ask"/>.
/// </summary>
public sealed class AiHost : IConsent, IDisposable
{
    readonly QuicklightSettings _settings;
    readonly System.Windows.Threading.Dispatcher _ui = Application.Current.Dispatcher;
    readonly KillSwitchTools _control;
    CancellationTokenSource? _cts;
    AnswerWindow? _answer;
    SiriAppWindow? _app;

    public ConversationStore Store { get; }
    public AiSession Session { get; }

    /// <summary>Each conversation's document edit mode (the tools and the conversation view's bar share it).</summary>
    public Quicklight.Core.Docs.EditSessions Edits { get; } = new();

    /// <summary>The conversation being answered right now, and what the AI is doing.</summary>
    public Conversation? BusyConversation { get; private set; }
    public AiState State { get; private set; } = AiState.Idle;

    /// <summary>The words for what it is doing (null before the first of a question).</summary>
    public string? Activity { get; private set; }
    // A model that thinks for long gets new words every few seconds; a tool's words stay.
    readonly System.Windows.Threading.DispatcherTimer _rethink = new() { Interval = TimeSpan.FromSeconds(5) };
    int _rethinks;

    /// <summary>Anything on screen that shows the AI changed: state, messages, history.</summary>
    public event Action? Changed;

    readonly SearchEngine _toolEngine;

    /// <summary>The running host (the settings window stops the model through it before deleting its files).</summary>
    public static AiHost? Current { get; private set; }

    /// <param name="storePath">Where conversations are kept; the README capture (tools\Showcase) passes its own.</param>
    public AiHost(QuicklightSettings settings, Func<IntPtr> messageWindow, string? storePath = null)
    {
        Current = this;
        _settings = settings;
        Store = new ConversationStore(storePath ?? ConversationStore.DefaultPath);
        Store.Changed += () => _ui.BeginInvoke(() => Changed?.Invoke());
        Edits.Changed += _ => _ui.BeginInvoke(() => Changed?.Invoke()); // may come from the tool thread

        // The model gets its own engine, like the MCP server: no probing of network paths it might be tricked into asking for.
        var everything = settings.FileSearch ? new Core.Everything.EverythingClient(TimeSpan.FromSeconds(15), failFast: false) : null;
        _toolEngine = new SearchEngine(settings, new UsageStore(null), everything: everything, fileTimeout: TimeSpan.FromSeconds(31), probeRemotePaths: false,
            rates: settings.CurrencyConversion ? SearchEngine.CreateRateStore() : null);
        // Every tool asks through the gate: by the permission level it runs at once or comes to this host's card.
        Func<PermissionLevel> level = () => Permission.Parse(_settings.QutraPermission);
        var gate = new PermissionGate(this, level, Notice);
        var tools = new List<IAgentTools>
        {
            new Quicklight.Core.Docs.WorkspaceTools(Edits, gate),
            new Quicklight.Core.Docs.ConvertTools(Edits),
            // 형식마다 도구 묶음을 더하는 곳: 파일이 대화에 나오면 그 형식의 도구가 보임. 코드의 검사·실행은 게이트에 스스로 물음.
            new Quicklight.Core.Docs.DocumentTools(Edits, [new Quicklight.Core.Docs.Formats.TxtTools(), new Quicklight.Core.Docs.Formats.MarkdownTools(), new Quicklight.Core.Docs.Formats.DocxTools(), new Quicklight.Core.Docs.Formats.XlsxTools(), new Quicklight.Core.Docs.Formats.PdfTools(),
                new Quicklight.Core.Docs.Formats.HtmlTools(), new Quicklight.Core.Docs.Formats.CssTools(),
                new Quicklight.Core.Docs.Formats.Code.JsonTools(), new Quicklight.Core.Docs.Formats.Code.JavaScriptTools(gate, level), new Quicklight.Core.Docs.Formats.Code.TypeScriptTools(gate, level),
                new Quicklight.Core.Docs.Formats.Code.PythonTools(gate, level), new Quicklight.Core.Docs.Formats.Code.JavaTools(gate, level),
                new Quicklight.Core.Docs.Formats.Code.CTools(gate, level), new Quicklight.Core.Docs.Formats.Code.CppTools(gate, level),
                new Quicklight.Core.Docs.Formats.Code.CSharpTools(gate, level), new Quicklight.Core.Docs.Formats.Code.RustTools(gate, level)]),
            // 이전 방식(브라우저 검색): search 결과의 web_search 행을 open 으로 브라우저에 띄움. WebSearchTools 로 대체.
            // new McpToolSource(new McpServer(_toolEngine, everything, new McpServer.Options(AllowOpen: true))),
            new McpToolSource(new McpServer(_toolEngine, everything, new McpServer.Options(AllowOpen: true, WebSearchRows: false))),
            new WebSearchTools(() => settings.WebSearch, userTexts: UserTexts),
            new ScreenTools(() => Context),
            new LauncherTools(gate.ConfirmAsync),
            new FileOrganizerTools(gate),
            new DesktopTools(ClipboardAccess.Read, ClipboardAccess.Write),
            // 수정 모드 대화에서는 원본이 아니라 실행 사본에서 (너무 크면 TerminalTools 가 그 오류를 모델에게 알림).
            new TerminalTools(gate, () => BusyConversation is { } c && Edits.For(c.Id) is { } ws ? Quicklight.Core.Docs.Formats.Code.RunCopy.Materialize(ws)
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), level),
        };
        // Computer control is its own switch (settings); its actions ask through the gate like every tool.
        _control = new KillSwitchTools(new AgentDesktopTools(), messageWindow, () => settings.ComputerControl, Cancel);
        tools.Add(_control);
        Session = new AiSession(Store, tools, gate, remote: () => settings.UsesOpenRouter
            ? new RemoteModel(Secret.Unprotect(settings.OpenRouterKey), settings.OpenRouterModel.Trim())
            : null);
        Session.StateChanged += s => _ui.BeginInvoke(() =>
        {
            State = s;
            Changed?.Invoke();
        });
        Session.ActivityChanged += text => _ui.BeginInvoke(() =>
        {
            Activity = text;
            _rethink.Stop();
            if (Core.Ai.ActivityText.IsThinking(text)) _rethink.Start();
            Changed?.Invoke();
        });
        _rethink.Tick += (_, _) =>
        {
            if (!IsBusy) { _rethink.Stop(); return; }
            Activity = Core.Ai.ActivityText.Thinking(++_rethinks);
            Changed?.Invoke();
        };
        PurgeOld();
    }

    public bool IsBusy => BusyConversation is not null;

    /// <summary>What the user wrote or selected: the only addresses read_page may open.</summary>
    IEnumerable<string> UserTexts() =>
        (BusyConversation?.Messages.ToList() ?? []).Where(m => m.Role == ChatRole.User).Select(m => m.Text).Append(Context?.Text ?? "");

    /// <summary>Settings changed: with Qutra off or on OpenRouter the local model leaves memory at once.</summary>
    public void ApplySettings()
    {
        if (!_settings.AiEnabled || _settings.UsesOpenRouter) Session.Stop();
        PurgeOld();
    }

    /// <summary>Applies "대화 유지": conversations older than the chosen period go (pinned ones stay). Edit sandboxes go after 7 days.</summary>
    public void PurgeOld()
    {
        TimeSpan? age = _settings.AiKeepConversations switch { "30d" => TimeSpan.FromDays(30), "1y" => TimeSpan.FromDays(365), _ => null };
        if (age is { } a) Store.PurgeOlderThan(a);
        Quicklight.Core.Docs.EditWorkspace.PurgeOlderThan(TimeSpan.FromDays(7));
    }

    // ---------- asking ----------

    /// <summary>
    /// A question from outside any open panel: starts a new conversation. The status capsule appears where
    /// <paramref name="origin"/> (physical pixels, the launcher's capsule) was, and grows into the answer panel.
    /// </summary>
    public bool Ask(string question, Rect origin, IntPtr returnTo, Brush capsuleTint, ImageSource? backdrop, Point backdropAt)
    {
        if (IsBusy) return false;
        if (!_settings.AiReady) { NotAvailable(); return false; }
        var conv = Store.Create();
        _answer ??= new AnswerWindow(this);
        _answer.Begin(conv, question, origin, returnTo, capsuleTint, backdrop, backdropAt);
        _ = SendAsync(conv, question, []);
        return true;
    }

    /// <summary>Sends one message in <paramref name="conv"/> (a follow-up, or the first message of a new conversation).</summary>
    public async Task SendAsync(Conversation conv, string text, IReadOnlyList<Attachment> attachments)
    {
        if (IsBusy || !_settings.AiEnabled) return; // off means no model in memory, also for a follow-up in an old conversation
        var cts = _cts = new CancellationTokenSource();
        BusyConversation = conv;
        State = AiState.Working;
        Activity = null;
        Changed?.Invoke();
        try { await Session.AskAsync(conv, text, attachments, cts.Token); }
        catch (OperationCanceledException) { } // Esc, or the panel was closed: the late answer is dropped
        catch (Exception ex) { Log.Error("ai ask failed", ex); }
        finally
        {
            if (_cts == cts) { _cts = null; BusyConversation = null; _rethink.Stop(); }
            Changed?.Invoke();
        }
    }

    /// <summary>Stops the answer in progress, including a computer-control action waiting for approval.</summary>
    public void Cancel() => _ui.BeginInvoke(() =>
    {
        _cts?.Cancel();
        _confirm?.TrySetResult(false);
    });

    // ---------- chosen outside the launcher ----------

    /// <summary>Files or text chosen elsewhere: the answer panel opens with them attached, ready for the question.</summary>
    public void Compose(IEnumerable<string> paths, string? draft, IntPtr returnTo)
    {
        if (!_settings.AiReady) { NotAvailable(); return; }
        _answer ??= new AnswerWindow(this);
        _answer.Compose(paths, draft, returnTo, acrylic: !_settings.Backdrop.Equals("solid", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- what the user was looking at ----------

    /// <summary>The window in front, the selected files and text, as of the last time the launcher opened (read by the AI's tools).</summary>
    public LauncherContext? Context { get; private set; }
    int _captureGen;

    /// <summary>
    /// Called as the launcher opens, before it takes the focus. Only reads when the AI is usable; the AI decides later
    /// whether any of it is needed (the get_context tool), nothing is sent anywhere by this.
    /// </summary>
    public void CaptureContext(IntPtr foreground)
    {
        Context = null;
        if (!_settings.AiReady) return;
        int gen = Interlocked.Increment(ref _captureGen);
        Task.Run(() => ScreenTools.Capture(foreground)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && gen == _captureGen) Context = t.Result; // an older, slower capture must not replace a newer one
        });
    }

    void NotAvailable() =>
        MessageBox.Show(_settings.UsesOpenRouter ? "Qutra를 쓰려면 설정에서 OpenRouter API 키와 모델을 입력해야 합니다."
                : "Qutra를 쓰려면 설정에서 모델을 내려받거나 OpenRouter를 연결해야 합니다.", "Quicklight", MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------- windows ----------

    public void OpenApp(Conversation? conv = null)
    {
        if (_app is null)
        {
            _app = new SiriAppWindow(this);
            _app.Closed += (_, _) => _app = null;
        }
        _app.Open(conv);
    }

    /// <summary>The answer panel's ↗ button: the same conversation continues in the app window.</summary>
    public void Expand(Conversation conv)
    {
        _answer?.CloseQuietly();
        OpenApp(conv);
    }

    public bool AnswerShowing => _answer?.Showing ?? false;

    /// <summary>Closes the answer panel as its own close button does (the app it came from gets the focus back).</summary>
    public void CloseAnswer()
    {
        if (_answer is not { Showing: true }) return;
        _answer.CloseAndReturn();
        ViewClosed();
    }

    public void ShowLast()
    {
        var c = Store.All.FirstOrDefault();
        if (c is null) OpenApp();
        else if (_settings.AiOpenWith == "new") OpenApp();
        else OpenApp(c);
    }

    // ---------- consent ----------

    TaskCompletionSource<bool>? _confirm;
    public string? PendingConfirmation { get; private set; }

    /// <summary>An action the permission level does not allow by itself asks here, in the conversation the user is looking at.</summary>
    public async Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct)
    {
        var summary = request.Sensitive ? request.Summary + "\n보안에 민감한 파일" : request.Summary;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _ui.InvokeAsync(() =>
        {
            if (!HasVisibleView) { tcs.TrySetResult(false); return; } // nobody could answer: refuse instead of hanging
            _confirm = tcs;
            PendingConfirmation = summary;
            Changed?.Invoke();
        });
        using var reg = ct.Register(() => tcs.TrySetResult(false));
        try { return await tcs.Task; }
        finally
        {
            await _ui.InvokeAsync(() =>
            {
                if (_confirm == tcs) { _confirm = null; PendingConfirmation = null; Changed?.Invoke(); }
            });
        }
    }

    public void Answer(bool allow) => _confirm?.TrySetResult(allow);

    /// <summary>
    /// An irreversible action the autonomous level ran without asking: a line in the conversation on screen. Not logged
    /// (it names files and targets) and not saved; with no view showing that conversation it is dropped.
    /// </summary>
    void Notice(string text) => _ui.BeginInvoke(() =>
    {
        if (BusyConversation is not { } conv) return;
        foreach (var chat in new[] { _answer is { Showing: true } a ? a.Chat : null, _app is { IsVisible: true } w ? w.Chat : null })
            if (chat is not null && ReferenceEquals(chat.Conversation, conv)) chat.AddNotice("자동 실행: " + text);
    });

    bool HasVisibleView => (_answer?.Showing ?? false) || (_app?.IsVisible ?? false);

    /// <summary>A window showing the conversation closed: work that nothing on screen shows any more stops.</summary>
    public void ViewClosed()
    {
        if (IsBusy && !HasVisibleView) Cancel();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _control.Dispose();
        Session.Dispose();
        _toolEngine.Dispose();
        Store.Flush();
    }

    // ---------- Esc as a kill switch while the AI is operating other apps ----------

    /// <summary>
    /// Wraps the computer-control tools: nothing is offered unless the setting is on, and while an action that changes
    /// something runs, Esc (a global hotkey) stops everything, even with another app in front.
    /// </summary>
    sealed class KillSwitchTools(IAgentTools inner, Func<IntPtr> window, Func<bool> enabled, Action stop) : IAgentTools, IDisposable
    {
        const int WmHotkey = 0x0312, Id = 0x5151;
        HwndSource? _source;
        int _running;

        public IReadOnlyList<AgentTool> Tools => enabled() ? inner.Tools : [];

        public int Priority => inner.Priority;

        public string Describe(string name, JsonObject args) => inner.Describe(name, args);

        public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
        {
            bool write = inner.Tools.FirstOrDefault(t => t.Name == name) is { ReadOnly: false };
            if (write) Arm(true);
            try { return await inner.CallAsync(name, args, ct); }
            finally { if (write) Arm(false); }
        }

        void Arm(bool on)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                var hwnd = window();
                if (hwnd == IntPtr.Zero) return;
                if (on)
                {
                    if (_running++ > 0) return;
                    _source = HwndSource.FromHwnd(hwnd);
                    _source?.AddHook(Hook);
                    RegisterHotKey(hwnd, Id, 0, 0x1B /* VK_ESCAPE */);
                }
                else if (--_running == 0)
                {
                    UnregisterHotKey(hwnd, Id);
                    _source?.RemoveHook(Hook);
                }
            });
        }

        IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == Id) { handled = true; stop(); }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_running > 0) { _running = 1; Arm(false); }
        }

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    }
}
