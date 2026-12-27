using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace Dr__Rosploitnik;

/// <summary>A single line in the output console (body line or a run-header chip).</summary>
public sealed class ConsoleLine
{
    public ConsoleLine(string text, IBrush brush, bool isHeader = false)
    {
        Text = text;
        Brush = brush;
        IsHeader = isHeader;
        IsBody = !isHeader;
    }

    public string Text { get; }
    public IBrush Brush { get; }
    public bool IsHeader { get; }
    public bool IsBody { get; }
}

/// <summary>One open editor tab: its own buffer, file path and dirty state.</summary>
public sealed class ScriptTab : System.ComponentModel.INotifyPropertyChanged
{
    private string _name;
    private string _text;
    private string _savedText;

    public ScriptTab(string name, string? path, string text)
    {
        _name = name;
        Path = path;
        _text = text;
        _savedText = text;
    }

    public string? Path { get; set; }

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; Raise(nameof(Name)); Raise(nameof(Header)); } }
    }

    public string Text
    {
        get => _text;
        set { if (_text != value) { _text = value; Raise(nameof(Header)); } }
    }

    /// <summary>Last content written to disk — what Name/Path refer to.</summary>
    public string SavedText
    {
        get => _savedText;
        set { if (_savedText != value) { _savedText = value; Raise(nameof(Header)); } }
    }

    public bool Dirty => _text != _savedText;

    /// <summary>Tab label: a ● marks unsaved changes.</summary>
    public string Header => (Dirty ? "● " : string.Empty) + _name;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

    public void RefreshHeader() => Raise(nameof(Header));
}

/// <summary>One row in the client picker: an attached Roblox process + its targeting checkbox.</summary>
public sealed class ClientRow : System.ComponentModel.INotifyPropertyChanged
{
    private bool _checked;
    public int Pid { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public bool Attached { get; init; }

    public bool Checked
    {
        get => _checked;
        set { if (_checked != value) { _checked = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Checked")); } }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Window
{
    private const int MaxConsoleLines = 2000;

    private static readonly IBrush BrushStdout = new SolidColorBrush(Color.Parse("#C9D2E3"));
    private static readonly IBrush BrushInfo = new SolidColorBrush(Color.Parse("#8AA4FF"));
    private static readonly IBrush BrushDim = new SolidColorBrush(Color.Parse("#77839A"));
    private static readonly IBrush BrushFaint = new SolidColorBrush(Color.Parse("#566176"));
    private static readonly IBrush BrushSuccess = new SolidColorBrush(Color.Parse("#3ECF8E"));
    private static readonly IBrush BrushWarn = new SolidColorBrush(Color.Parse("#E8B45A"));
    private static readonly IBrush BrushError = new SolidColorBrush(Color.Parse("#F26D7D"));
    private static readonly IBrush BrushViolet = new SolidColorBrush(Color.Parse("#C4B5FD"));

    private static readonly IBrush PillReadyBg = new SolidColorBrush(Color.Parse("#123528"));
    private static readonly IBrush PillReadyLine = new SolidColorBrush(Color.Parse("#2A5B49"));
    private static readonly IBrush PillRunningBg = new SolidColorBrush(Color.Parse("#2B2313"));
    private static readonly IBrush PillRunningLine = new SolidColorBrush(Color.Parse("#5C4A22"));
    private static readonly IBrush PillInjectedBg = new SolidColorBrush(Color.Parse("#1C2238"));
    private static readonly IBrush PillInjectedLine = new SolidColorBrush(Color.Parse("#3A4578"));

    private readonly LuaRuntime _runtime = new();
    private readonly ObservableCollection<ConsoleLine> _lines = new();
    private readonly ConcurrentQueue<(string Line, LuaOutputKind Kind)> _pendingOutput = new();
    private int _drainPosted;
    private readonly TextMate.Installation _textMate;

    // Roblox execution path: Xeno.dll when available on Windows, otherwise the
    // local NLua VM (also used as the fallback when no Roblox client is attached).
    private readonly DispatcherTimer _xenoPoll;
    private XenoApi? _xeno;
    private string? _xenoError;
    private bool _xenoAttached;
    private bool _xenoPollBusy;
    private int _xenoPollFailures;
    private IReadOnlyList<XenoClient> _xenoClients = Array.Empty<XenoClient>();

    // Sidebar: saved scripts on disk.
    private readonly ScriptLibrary _library = new();

    // Open editor tabs (multi-tab buffers; the ListBox selection drives which
    // one is loaded into the TextEditor).
    private readonly ObservableCollection<ScriptTab> _tabs = new();
    private ScriptTab? _activeTab;

    // Output capture for the Xeno path (file-based; see ConsoleCapture).
    private readonly ConsoleCapture _capture = new();
    private readonly DispatcherTimer _capturePoll;
    private bool _capturePending;
    private bool _captureUnavailableReported;
    private DateTime _captureRunStarted;

    // Client picker rows (PID → checked targeting).
    private readonly ObservableCollection<ClientRow> _clientRows = new();

    private string? _filePath;
    private string _fileName = "untitled.lua";
    private bool _injected;    private bool _running;
    private int _runSeq;

    public MainWindow()
    {
        InitializeComponent();

        _textMate = SetupEditor();
        ConsoleItems.ItemsSource = _lines;
        ClientList.ItemsSource = _clientRows;
        LibList.ItemsSource = _library.Enumerate();
        LibPathText.Text = _library.Directory;
        TabList.ItemsSource = _tabs;
        TabList.SelectionChanged += OnTabSelectionChanged;
        Editor.TextChanged += (_, _) => _activeTab?.RefreshHeader();
        _runtime.Output += OnLuaOutput;

        _xenoPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _xenoPoll.Tick += OnXenoPollTick;

        _capturePoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _capturePoll.Tick += OnCaptureTick;

        // The first tab carries the sample buffer; selecting it loads it in.
        _tabs.Add(new ScriptTab("untitled.lua", null, SampleScript));
        TabList.SelectedIndex = 0;
        Editor.ScrollToHome();
        AppendLine("Dr Rosploitnik · Lua 5.4 sandbox ready", BrushSuccess);
        AppendLine("Ctrl+Enter runs the active tab · Ctrl+T new tab · Inject attaches via Xeno · output streams here", BrushDim);

        UpdateFileLabel();
        UpdateCaretStatus();
        UpdateUiState();

        // Tunneling so Ctrl+Enter reaches the executor even while the editor has focus.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            Editor.Focus();
            Editor.CaretOffset = 0;
            Editor.ScrollToHome();
        };
        Closing += (_, _) =>
        {
            _xenoPoll.Stop();
            _capturePoll.Stop();
            _runtime.Cancel();
        };
        Closed += (_, _) =>
        {
            _xenoPoll.Stop();
            _capturePoll.Stop();
            _textMate.Dispose();
            _ = _runtime.DisposeAsync();
        };
    }

    private TextMate.Installation SetupEditor()
    {
        // Atom One Dark: the closest shipped match to GitHub-dark; the editor
        // background itself is the app's #0D1117 (see EditorBg).
        var registryOptions = new RegistryOptions(ThemeName.AtomOneDark);
        var installation = Editor.InstallTextMate(registryOptions);
        installation.SetGrammar(registryOptions.GetScopeByExtension(".lua"));

        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 2;
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.TextArea.SelectionBrush = new SolidColorBrush(Color.Parse("#993B2F6F"));
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaretStatus();

        return installation;
    }

    // ───────────────────────── console ─────────────────────────

    // Called from the Lua worker thread. Lines are queued and drained on the UI
    // thread in FIFO order; ExecuteAsync drains synchronously before reporting
    // the completion line, so "finished" can never overtake earlier output.
    private void OnLuaOutput(string line, LuaOutputKind kind)
    {
        _pendingOutput.Enqueue((line, kind));
        if (Interlocked.Exchange(ref _drainPosted, 1) == 0)
            Dispatcher.UIThread.Post(DrainOutput);
    }

    private void DrainOutput()
    {
        Interlocked.Exchange(ref _drainPosted, 0);
        while (_pendingOutput.TryDequeue(out var item))
        {
            IBrush brush = item.Kind switch
            {
                LuaOutputKind.Error => BrushError,
                LuaOutputKind.Warning => BrushWarn,
                LuaOutputKind.Success => BrushSuccess,
                LuaOutputKind.Info => BrushDim,
                _ => BrushStdout,
            };
            AppendLine(item.Line, brush);
        }
    }

    private void AppendLine(string text, IBrush brush)
    {
        _lines.Add(new ConsoleLine(text, brush));
        while (_lines.Count > MaxConsoleLines)
            _lines.RemoveAt(0);

        // Wait for the new item to be laid out, then keep the newest line visible.
        Dispatcher.UIThread.Post(() => ConsoleScroll.ScrollToEnd(), DispatcherPriority.Background);
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _lines.Clear();
    }

    // ───────────────────────── execute / stop ─────────────────────────

    private async void OnRunClick(object? sender, RoutedEventArgs e) => await ExecuteAsync();

    private void OnStopClick(object? sender, RoutedEventArgs e)
    {
        if (!_running)
            return;
        _runtime.Cancel();
        DrainOutput(); // keep output already printed ahead of the stop notice
        AppendLine("… stopping requested", BrushWarn);
    }

    private async Task ExecuteAsync()
    {
        if (_running)
            return;

        string code = Editor.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(code))
        {
            AppendLine("Nothing to execute — the editor is empty", BrushWarn);
            return;
        }

        _running = true;
        UpdateUiState();
        _runSeq++;

        // Roblox path: when attached through Xeno and at least one client is ready,
        // send the script to every attached client process. Xeno.Execute is
        // fire-and-forget, so printed output appears in Roblox (and Xeno's own UI),
        // not in this console.
        if (_xenoAttached && _xeno is not null)
        {
            XenoApi xeno = _xeno;
            IReadOnlyList<XenoClient> clients;
            try
            {
                clients = await Task.Run(() => xeno.GetClients());
                _xenoClients = clients;
            }
            catch (Exception ex)
            {
                AppendLine("xeno client check failed: " + ex.Message, BrushError);
                clients = Array.Empty<XenoClient>();
            }

            List<XenoClient> ready = clients
                .Where(c => c.State == XenoClientState.Attached && c.Pid > 0)
                .ToList();
            SyncClientRows(clients);

            // Only the clients ticked in the picker get the script; a client
            // without a row yet (first run before the poll) counts as checked.
            List<XenoClient> targets = ready
                .Where(c => _clientRows.FirstOrDefault(r => r.Pid == c.Pid)?.Checked ?? true)
                .ToList();

            if (ready.Count > 0 && targets.Count == 0)
            {
                AppendLine("no clients selected — tick at least one in the CLIENTS panel", BrushWarn);
                _running = false;
                UpdateUiState();
                Editor.Focus();
                return;
            }

            if (targets.Count > 0)
            {
                AppendLine($"▶ run #{_runSeq} — {_fileName} (Xeno → {targets.Count} client{(targets.Count == 1 ? "" : "s")})", BrushInfo);
                try
                {
                    // Console capture: prefix a prelude that mirrors print/warn
                    // into Xeno's workspace log file; we poll it back in below.
                    _capture.BeginRun();
                    _captureRunStarted = DateTime.UtcNow;
                    _capturePending = true;
                    _capturePoll.Start();

                    string wrapped = ConsoleCapture.BuildScript(code, ConsoleCapture.LogPath);

                    var sw = Stopwatch.StartNew();
                    xeno.Execute(wrapped, targets.Select(c => c.Pid).ToList());
                    sw.Stop();
                    AppendLine($"✓ sent to {string.Join(", ", targets.Select(c => c.DisplayName))} in {sw.ElapsedMilliseconds} ms", BrushSuccess);
                    AppendLine("  output streams here when the client exposes writefile (else it stays in Roblox)", BrushDim);
                }
                catch (Exception ex)
                {
                    _capturePending = false;
                    _capturePoll.Stop();
                    AppendLine("xeno execute failed: " + ex.Message, BrushError);
                }
                finally
                {
                    _running = false;
                    UpdateUiState();
                    Editor.Focus();
                }
                return;
            }

            AppendLine("⚠ no attached Roblox client — falling back to the local Lua VM", BrushWarn);
        }

        string mode = _runtime.Attached ? "persistent VM · state persists" : "fresh VM";
        AppendLine($"▶ run #{_runSeq} — {_fileName} ({mode})", BrushInfo);

        try
        {
            LuaRunResult result = await _runtime.RunAsync(code);
            DrainOutput(); // every streamed line lands before the completion summary
            ReportResult(result);
        }
        catch (Exception ex)
        {
            AppendLine("runtime error: " + ex.Message, BrushError);
        }
        finally
        {
            _running = false;
            UpdateUiState();
            Editor.Focus();
        }
    }

    private void ReportResult(LuaRunResult result)
    {
        if (result.Ok)
        {
            if (result.ReturnValues.Count > 0)
                AppendLine("return → " + string.Join(", ", result.ReturnValues), BrushSuccess);
            AppendLine($"✓ finished in {result.ElapsedMs} ms", BrushFaint);
        }
        else if (result.Cancelled)
        {
            AppendLine($"■ stopped after {result.ElapsedMs} ms", BrushWarn);
        }
        else if (result.TimedOut)
        {
            AppendLine($"✕ execution limit of {LuaRuntime.DefaultTimeoutMs} ms exceeded — run aborted", BrushError);
        }
        else
        {
            AppendLine(result.Error ?? "unknown Lua error", BrushError);
        }
    }

    // ───────────────────────── inject / detach ─────────────────────────

    private bool EnsureXeno(out string? error)
    {
        if (_xeno is not null)
        {
            error = null;
            return true;
        }
        if (_xenoError is not null)
        {
            error = _xenoError;
            return false;
        }

        try
        {
            XenoApi api = XenoApi.Create();
            if (!api.Initialize(false))
            {
                error = _xenoError = "Xeno.dll Initialize() returned false";
                return false;
            }
            _xeno = api;
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = _xenoError = ex.Message;
            return false;
        }
    }

    private async void OnInjectClick(object? sender, RoutedEventArgs e)
    {
        if (_running)
            return;

        bool attach = !_injected;
        InjectButton.IsEnabled = false;
        try
        {
            if (attach)
            {
                if (EnsureXeno(out string? xenoError))
                {
                    XenoApi xeno = _xeno!;
                    xeno.SetSetting(XenoApi.SettingAutoAttach, 1);
                    xeno.Attach();
                    _xenoAttached = true;
                    _xenoClients = Array.Empty<XenoClient>();
                    _xenoPollFailures = 0;
                    _injected = true;
                    AppendLine($"● injected — Xeno {xeno.Version} attached; scanning for Roblox clients…", BrushSuccess);
                    AppendLine("  Execute sends the buffer to the clients you tick; their output streams back here when writefile is available.", BrushDim);
                    _xenoPoll.Start();
                    await PollXenoAsync();
                }
                else
                {
                    AppendLine($"Xeno unavailable ({xenoError}) — using a persistent local Lua VM instead", BrushWarn);
                    await _runtime.SetAttachedAsync(true);
                    _injected = true;
                    AppendLine("● injected — persistent Lua VM attached; globals persist between runs", BrushSuccess);
                    AppendLine("  try:  counter = (counter or 0) + 1  print(\"run\", counter)  then Execute again", BrushDim);
                }
            }
            else if (_xenoAttached)
            {
                _xenoPoll.Stop();
                _capturePoll.Stop();
                _capturePending = false;
                _xenoAttached = false;
                _xenoClients = Array.Empty<XenoClient>();
                _injected = false;
                AppendLine("○ detached — stopped routing scripts to Roblox (Xeno stays loaded in the background)", BrushDim);
            }
            else
            {
                await _runtime.SetAttachedAsync(false);
                _injected = false;
                AppendLine("○ detached — state released; the next run starts a fresh VM", BrushDim);
            }
        }
        catch (Exception ex)
        {
            AppendLine("inject failed: " + ex.Message, BrushError);
        }
        finally
        {
            InjectButton.IsEnabled = true;
            UpdateUiState();
        }
    }

    private async void OnXenoPollTick(object? sender, EventArgs e) => await PollXenoAsync();

    private async Task PollXenoAsync()
    {
        if (!_xenoAttached || _xeno is null || _xenoPollBusy)
            return;

        _xenoPollBusy = true;
        try
        {
            XenoApi xeno = _xeno;
            IReadOnlyList<XenoClient> clients = await Task.Run(() => xeno.GetClients());
            if (!_xenoAttached)
                return;

            bool changed = !ClientsEqual(_xenoClients, clients);
            _xenoClients = clients;
            _xenoPollFailures = 0;

            if (changed)
                SyncClientRows(clients);

            if (changed)
            {
                if (clients.Count == 0)
                {
                    AppendLine("  waiting for a Roblox client — open Roblox and Xeno will attach to it", BrushDim);
                }
                else
                {
                    AppendLine("  clients: " + string.Join(", ", clients.Select(DescribeXenoClient)), BrushDim);
                }
            }
            UpdateUiState();
        }
        catch (Exception ex)
        {
            if (++_xenoPollFailures == 1)
                AppendLine("xeno client poll failed: " + ex.Message, BrushError);
        }
        finally
        {
            _xenoPollBusy = false;
        }
    }

    private static bool ClientsEqual(IReadOnlyList<XenoClient> a, IReadOnlyList<XenoClient> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Pid != b[i].Pid || a[i].State != b[i].State ||
                a[i].Name != b[i].Name || a[i].PlaceId != b[i].PlaceId)
                return false;
        }
        return true;
    }

    private static string DescribeXenoClient(XenoClient c)
    {
        string state = c.State switch
        {
            XenoClientState.Attached => "attached",
            XenoClientState.Waiting => "waiting",
            XenoClientState.Attaching => "attaching",
            XenoClientState.Failed => "failed",
            _ => c.State.ToString(),
        };
        string name = string.IsNullOrWhiteSpace(c.Name) ? "Roblox" : c.Name;
        string place = c.PlaceId > 0 ? $" @ place {c.PlaceId}" : string.Empty;
        return $"{name} (PID {c.Pid}) — {state}{place}";
    }

    private void UpdateUiState()
    {
        RunButton.IsEnabled = !_running;
        StopButton.IsVisible = _running;
        InjectButton.IsEnabled = !_running;
        OpenButton.IsEnabled = !_running;
        SaveButton.IsEnabled = !_running;

        InjectLabel.Text = _injected ? "Detach" : "Inject";
        InjectButton.Classes.Set("attached", _injected);
        InjectIcon.Stroke = _injected ? BrushSuccess : BrushViolet;

        int readyCount = 0;
        if (_xenoAttached)
        {
            foreach (XenoClient c in _xenoClients)
                if (c.State == XenoClientState.Attached)
                    readyCount++;
        }
        RuntimeText.Text = _xenoAttached
            ? (_xenoClients.Count == 0
                ? "Xeno · waiting for Roblox"
                : $"Xeno · {_xenoClients.Count} client{(_xenoClients.Count == 1 ? "" : "s")}")
            : "Lua 5.4 · NLua runtime";

        ClientCountText.Text = _clientRows.Count == 0
            ? "none"
            : $"{_clientRows.Count} · {_clientRows.Count(r => r.Checked)} ticked";
        if (_xenoAttached)
        {
            int attachedRows = _clientRows.Count(r => r.Attached);
            ClientHintText.Text = attachedRows == 0
                ? "No clients yet — open Roblox and Xeno will attach."
                : "Execute sends the script to ticked, attached clients.";
        }
        else
        {
            ClientHintText.Text = "Not injected — click Inject to start targeting.";
        }

        StateDot.Classes.Set("running", _running);

        if (_running)
        {
            StateText.Text = "Running";
            StateText.Foreground = BrushWarn;
            StateDot.Fill = BrushWarn;
            StatePill.Background = PillRunningBg;
            StatePill.BorderBrush = PillRunningLine;
        }
        else if (_injected)
        {
            StateText.Text = _xenoAttached
                ? (readyCount > 0 ? $"Injected · {readyCount} client{(readyCount == 1 ? "" : "s")}" : "Injected · waiting")
                : "Injected";
            StateText.Foreground = BrushViolet;
            StateDot.Fill = BrushViolet;
            StatePill.Background = PillInjectedBg;
            StatePill.BorderBrush = PillInjectedLine;
        }
        else
        {
            StateText.Text = "Ready";
            StateText.Foreground = BrushSuccess;
            StateDot.Fill = BrushSuccess;
            StatePill.Background = PillReadyBg;
            StatePill.BorderBrush = PillReadyLine;
        }
    }

    // ───────────────────────── open / save ─────────────────────────

    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await OpenFileAsync();

    private async Task OpenFileAsync()
    {
        if (_running)
            return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open Lua script",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Lua script") { Patterns = new[] { "*.lua" } },
                    FilePickerFileTypes.All,
                },
            });
            if (files.Count == 0)
                return;

            string? path = files[0].TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
            {
                AppendLine("open failed: only local files are supported", BrushError);
                return;
            }

            string text = await File.ReadAllTextAsync(path);
            string name = Path.GetFileName(path);

            // Reuse a pristine first tab (blank or still showing the sample)
            // instead of spawning a second tab for every single open.
            if (_activeTab is { Path: null } tab &&
                !tab.Dirty &&
                (string.IsNullOrWhiteSpace(Editor.Text) || Editor.Text == SampleScript))
            {
                tab.Name = name;
                tab.Path = path;
                tab.SavedText = text;
                tab.Text = text;
                Editor.Text = text;
                Editor.CaretOffset = 0;
                Editor.ScrollToHome();
                _filePath = path;
                _fileName = name;
                UpdateFileLabel();
            }
            else
            {
                OpenPathInTabs(path, text);
            }

            Editor.Focus();
            AppendLine($"opened {path}", BrushDim);
        }
        catch (Exception ex)
        {
            AppendLine("open failed: " + ex.Message, BrushError);
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e) => await SaveFileAsync();

    private async Task SaveFileAsync()
    {
        if (_running)
            return;

        try
        {
            string? path = _filePath;
            if (string.IsNullOrEmpty(path))
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save Lua script",
                    SuggestedFileName = _fileName,
                    DefaultExtension = "lua",
                    ShowOverwritePrompt = true,
                    FileTypeChoices = new[]
                    {
                        new FilePickerFileType("Lua script") { Patterns = new[] { "*.lua" } },
                    },
                });
                if (file is null)
                    return;

                path = file.TryGetLocalPath();
                if (string.IsNullOrEmpty(path))
                {
                    AppendLine("save failed: only local files are supported", BrushError);
                    return;
                }
            }

            await File.WriteAllTextAsync(path, Editor.Text ?? string.Empty);
            _filePath = path;
            _fileName = Path.GetFileName(path);
            if (_activeTab is not null)
            {
                _activeTab.Path = path;
                _activeTab.Name = _fileName;
                _activeTab.SavedText = Editor.Text ?? string.Empty;
            }
            UpdateFileLabel();
            AppendLine($"saved {path} ({new FileInfo(path).Length} bytes)", BrushDim);
            Editor.Focus();
        }
        catch (Exception ex)
        {
            AppendLine("save failed: " + ex.Message, BrushError);
        }
    }

    // ───────────────────────── tabs · rail · splitters ─────────────────────────

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (TabList.SelectedItem is ScriptTab tab)
            SwitchTo(tab);
    }

    /// <summary>Swap the editor buffer between tabs (persisting the outgoing one).</summary>
    private void SwitchTo(ScriptTab tab)
    {
        if (!ReferenceEquals(_activeTab, tab))
        {
            if (_activeTab is not null)
                _activeTab.Text = Editor.Text;   // keeps dirty state honest
            _activeTab = tab;
            Editor.Text = tab.Text;
            Editor.CaretOffset = 0;
            Editor.ScrollToHome();
        }
        _filePath = tab.Path;
        _fileName = tab.Name;
        UpdateFileLabel();
    }

    /// <summary>Create a tab and make it the selected one (fires SwitchTo).</summary>
    private ScriptTab AddTab(string name, string? path, string text)
    {
        var tab = new ScriptTab(name, path, text);
        _tabs.Add(tab);
        TabList.SelectedItem = tab;
        // If selection did not change (same reference impossible here) ensure active:
        if (!ReferenceEquals(_activeTab, tab))
            SwitchTo(tab);
        return tab;
    }

    /// <summary>Activate the tab bound to <paramref name="path"/>, or create one for it.</summary>
    private ScriptTab OpenPathInTabs(string path, string text)
    {
        ScriptTab? existing = _tabs.FirstOrDefault(t =>
            t.Path is not null && string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.SavedText = text;
            existing.Text = text;
            if (ReferenceEquals(_activeTab, existing))
            {
                // already showing this tab — just replace the buffer
                Editor.Text = text;
                Editor.CaretOffset = 0;
                Editor.ScrollToHome();
                _filePath = existing.Path;
                _fileName = existing.Name;
                UpdateFileLabel();
            }
            else
            {
                TabList.SelectedItem = existing;
            }
            return existing;
        }
        return AddTab(Path.GetFileName(path), path, text);
    }

    private void OnNewTabClick(object? sender, RoutedEventArgs e)
    {
        int n = 2;
        string name;
        do { name = $"untitled{n++}.lua"; } while (_tabs.Any(t => t.Name == name));
        AddTab(name, null, string.Empty);
    }

    private void OnTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ScriptTab tab })
            return;
        int idx = _tabs.IndexOf(tab);
        if (idx < 0)
            return;

        bool wasActive = ReferenceEquals(_activeTab, tab);
        _tabs.RemoveAt(idx);

        if (_tabs.Count == 0)
        {
            _activeTab = null;
            _tabs.Add(new ScriptTab("untitled.lua", null, string.Empty));
            TabList.SelectedIndex = 0;
            return;
        }
        if (wasActive)
            TabList.SelectedIndex = Math.Min(idx, _tabs.Count - 1);
    }

    // ── icon rail ──

    private void OnRailScriptsClick(object? sender, RoutedEventArgs e)
    {
        bool show = RailScriptsButton.IsChecked == true;
        LeftPanel.IsVisible = show;
        LeftHandle.IsVisible = show;
    }

    private void OnRailClientsClick(object? sender, RoutedEventArgs e)
    {
        bool show = RailClientsButton.IsChecked == true;
        RightPanel.IsVisible = show;
        RightHandle.IsVisible = show;
    }

    // ── drag handles ──

    private bool _dragging;
    private double _dragOrigin;
    private double _dragStartWidth;

    private void BeginDrag(PointerPressedEventArgs e, Control handle, double start)
    {
        _dragging = true;
        _dragOrigin = e.GetPosition(this).X;
        _dragStartWidth = start;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnLeftHandleDown(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control c)
            BeginDrag(e, c, LeftPanel.Width);
    }

    private void OnLeftHandleMove(object? sender, PointerEventArgs e)
    {
        if (!_dragging || LeftPanel is null)
            return;
        double dx = e.GetPosition(this).X - _dragOrigin;
        LeftPanel.Width = Math.Clamp(_dragStartWidth + dx, 170, 420);
    }

    private void OnRightHandleDown(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control c)
            BeginDrag(e, c, RightPanel.Width);
    }

    private void OnRightHandleMove(object? sender, PointerEventArgs e)
    {
        if (!_dragging || RightPanel is null)
            return;
        double dx = e.GetPosition(this).X - _dragOrigin;
        RightPanel.Width = Math.Clamp(_dragStartWidth - dx, 190, 440);
    }

    private void OnVHandleDown(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control c)
            BeginDrag(e, c, ConsolePanel.Height);
    }

    private void OnVHandleMove(object? sender, PointerEventArgs e)
    {
        if (!_dragging || ConsolePanel is null)
            return;
        double dy = e.GetPosition(this).Y - _dragOrigin;
        ConsolePanel.Height = Math.Clamp(_dragStartWidth - dy, 110, 640);
    }

    private void OnLeftHandleUp(object? sender, PointerReleasedEventArgs e)
    {
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void OnRightHandleUp(object? sender, PointerReleasedEventArgs e)
    {
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void OnVHandleUp(object? sender, PointerReleasedEventArgs e)
    {
        _dragging = false;
        e.Pointer.Capture(null);
    }

    // ───────────────────────── client picker · script library · capture ─────────────────────────

    /// <summary>Rebuild picker rows from a fresh client list, keeping check state per PID.</summary>
    private void SyncClientRows(IReadOnlyList<XenoClient> clients)
    {
        var previous = _clientRows.ToDictionary(r => r.Pid, r => r.Checked);
        var next = new List<ClientRow>(clients.Count);
        foreach (XenoClient c in clients)
        {
            string name = string.IsNullOrWhiteSpace(c.Name) ? "Roblox" : c.Name;
            string place = c.PlaceId > 0 ? $"place {c.PlaceId}" : "no place";
            string state = c.State switch
            {
                XenoClientState.Attached => "attached",
                XenoClientState.Waiting => "waiting",
                XenoClientState.Attaching => "attaching",
                XenoClientState.Failed => "failed",
                _ => c.State.ToString(),
            };
            next.Add(new ClientRow
            {
                Pid = c.Pid,
                Title = $"{name}",
                Detail = $"PID {c.Pid} · {place} · {state}",
                Attached = c.State == XenoClientState.Attached,
                Checked = previous.TryGetValue(c.Pid, out bool was)
                    ? was
                    : c.State == XenoClientState.Attached,
            });
        }

        _clientRows.Clear();
        foreach (ClientRow row in next)
            _clientRows.Add(row);
    }

    private void OnClientsAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (ClientRow row in _clientRows)
            row.Checked = true;
    }

    private void OnClientsNoneClick(object? sender, RoutedEventArgs e)
    {
        foreach (ClientRow row in _clientRows)
            row.Checked = false;
    }

    // ── script library ──

    private void OnLibRefreshClick(object? sender, RoutedEventArgs e)
    {
        LibList.ItemsSource = _library.Enumerate();
    }

    private void OnLibSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_running || LibList.SelectedItem is not string name)
            return;
        try
        {
            string path = _library.PathFor(name);
            string text = _library.Read(name);
            OpenPathInTabs(path, text);
            LibNameBox.Text = name;
            AppendLine($"loaded {name} from the library", BrushDim);
            Editor.Focus();
        }
        catch (Exception ex)
        {
            AppendLine("library load failed: " + ex.Message, BrushError);
        }
    }

    private async void OnLibSaveClick(object? sender, RoutedEventArgs e) => await SaveToLibraryAsync();

    private async void OnLibNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await SaveToLibraryAsync();
    }

    private async Task SaveToLibraryAsync()
    {
        if (_running)
            return;

        string raw = LibNameBox.Text?.Trim() ?? string.Empty;
        if (raw.Length == 0 && LibList.SelectedItem is string selected)
            raw = selected;
        if (raw.Length == 0)
            raw = _fileName;

        string name = ScriptLibrary.Sanitize(raw);
        try
        {
            await Task.Run(() => _library.Write(name, Editor.Text ?? string.Empty));
            LibNameBox.Text = name;
            LibList.ItemsSource = _library.Enumerate();
            string libPath = _library.PathFor(name);
            _filePath = libPath;
            _fileName = name;
            if (_activeTab is not null)
            {
                _activeTab.Path = libPath;
                _activeTab.Name = name;
                _activeTab.SavedText = Editor.Text ?? string.Empty;
            }
            UpdateFileLabel();
            AppendLine($"saved to library: {name}", BrushSuccess);
        }
        catch (Exception ex)
        {
            AppendLine("library save failed: " + ex.Message, BrushError);
        }
    }

    private void OnLibDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (LibList.SelectedItem is not string name)
        {
            AppendLine("pick a script in the library first", BrushWarn);
            return;
        }
        try
        {
            _library.Delete(name);
            LibList.ItemsSource = _library.Enumerate();
            // If the active tab pointed at the deleted file, keep the buffer
            // but unbind it so the next save asks for a new location.
            if (_activeTab is { Path: string p } &&
                string.Equals(p, _library.PathFor(name), StringComparison.OrdinalIgnoreCase))
            {
                _activeTab.Path = null;
                _filePath = null;
            }
            AppendLine($"deleted {name} from the library", BrushDim);
        }
        catch (Exception ex)
        {
            AppendLine("library delete failed: " + ex.Message, BrushError);
        }
    }

    // ── console capture ──

    private void OnCaptureTick(object? sender, EventArgs e)
    {
        if (!_capturePending)
        {
            _capturePoll.Stop();
            return;
        }

        IReadOnlyList<(string Kind, string Text)> lines = _capture.Poll();
        foreach ((string kind, string text) in lines)
        {
            IBrush brush = kind switch
            {
                "W" => BrushWarn,
                "E" => BrushError,
                "I" => BrushDim,
                _ => BrushStdout,
            };
            AppendLine(text, brush);
        }

        if (_capture.SawFile)
            return; // keep streaming while attached (scripts may print later)

        if ((DateTime.UtcNow - _captureRunStarted).TotalSeconds > 3)
        {
            _capturePending = false;
            _capturePoll.Stop();
            if (!_captureUnavailableReported)
            {
                _captureUnavailableReported = true;
                AppendLine("console capture unavailable — this Xeno build exposes no writefile API; output stays in Roblox", BrushWarn);
            }
        }
    }

    // ───────────────────────── shortcuts / status ─────────────────────────

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl)
            return;

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                await ExecuteAsync();
                break;
            case Key.S:
                e.Handled = true;
                await SaveFileAsync();
                break;
            case Key.O:
                e.Handled = true;
                await OpenFileAsync();
                break;
            case Key.T:
                e.Handled = true;
                OnNewTabClick(null, new RoutedEventArgs());
                break;
            case Key.W:
                e.Handled = true;
                if (_activeTab is not null)
                    OnTabCloseClick(new Button { Tag = _activeTab }, new RoutedEventArgs());
                break;
        }
    }

    private void UpdateFileLabel()
    {
        string name = _activeTab?.Name ?? "untitled.lua";
        Title = $"Dr Rosploitnik — {name}";
    }

    private void UpdateCaretStatus()
    {
        var caret = Editor.TextArea.Caret;
        CaretText.Text = $"Ln {caret.Line}, Col {caret.Column}";
    }

    // ───────────────────────── sample buffer ─────────────────────────

    private const string SampleScript = """
        -- Dr Rosploitnik · Lua 5.4 (NLua) sandbox
        -- Execute: Ctrl+Enter   ·   Open: Ctrl+O   ·   Save: Ctrl+S
        --
        -- Inject attaches a persistent VM: globals survive between runs.
        --   counter = (counter or 0) + 1
        --   print("run", counter)
        -- Detach releases that state.
        --
        -- The sandbox removes os, io, debug, package, require, luanet, etc.
        -- A 5 second instruction-count guard aborts runaway loops (Stop
        -- cancels immediately); the VM stays usable afterwards.

        local function greet(name, n)
            local parts = {}
            for i = 1, n do
                parts[#parts + 1] = string.format("%s #%d", name, i)
            end
            return table.concat(parts, ", ")
        end

        print("hello from " .. _VERSION)
        print(greet("Dr Rosploitnik", 3))

        local sum = 0
        for i = 1, 1000 do
            sum = sum + i
        end
        print("1 + 2 + ... + 1000 =", sum)

        -- Uncomment to watch the 5 s runaway guard abort this script:
        -- while true do end
        """;
}
