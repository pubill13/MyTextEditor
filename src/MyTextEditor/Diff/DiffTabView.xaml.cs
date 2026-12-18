using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using MyTextEditor.Models;
using Microsoft.Win32;
using MyTextEditor.Controls;
using MyTextEditor.Core;
using MyTextEditor.Core.Models;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfButton = System.Windows.Controls.Button;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfSaveFileDialog = Microsoft.Win32.SaveFileDialog;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfStackPanel = System.Windows.Controls.StackPanel;

namespace MyTextEditor.Diff;

public partial class DiffTabView : System.Windows.Controls.UserControl
{
    private readonly TextDiffEngine _diffEngine = new();
    private readonly TextMergeService _mergeService = new();
    private readonly DocumentFileService _fileService = new();
    private readonly SemaphoreSlim _leftSaveGate = new(1, 1);
    private readonly SemaphoreSlim _rightSaveGate = new(1, 1);
    private DiffWindowCallbacks _callbacks;
    private DiffAppearance _appearance;
    private readonly DispatcherTimer _recompareTimer;
    private ScintillaEditorHost _leftEditor = null!;
    private ScintillaEditorHost _rightEditor = null!;
    private DiffEndpoint _left;
    private DiffEndpoint _right;
    private TextDiffResult? _result;
    private int _currentBlockIndex = -1;
    private int _generation;
    private static readonly SemaphoreSlim _compareGate = new(1, 1);
    private CancellationTokenSource? _comparisonCancellation;
    private bool _updatingEditors;
    private bool _updatingReadOnlyChecks;
    private bool _syncingScroll;
    private bool _resourcesReleased;
    private bool _initialized;
    private bool _leftDirty;
    private bool _rightDirty;
    private bool _isActive;
    private bool _gutterScheduled;
    private bool _highlightClearScheduled;
    private string _highlightColor;
    private readonly List<WpfStackPanel> _gutterPool = [];
    private readonly List<System.Windows.Shapes.Polygon> _gutterConnections = [];
    private readonly SortedSet<int> _visibleBlocks = [];

    public DiffTabView(DiffEndpoint left, DiffEndpoint right, DiffWindowOptions options,
        DiffWindowCallbacks callbacks, DiffAppearance appearance)
    {
        InitializeComponent();
        _left = left;
        _right = right;
        _callbacks = callbacks;
        _highlightColor = callbacks.HighlightColor;
        _appearance = appearance;
        PathBar.SubmitRequested += async left => await LoadPathAsync(left);
        PathBar.BrowseRequested += async left => await ChooseFileAsync(left);
        PathBar.PathsDropped += async (left, paths) => await LoadDroppedSideAsync(left, paths);
        IgnoreWhitespaceCheck.IsChecked = options.IgnoreWhitespace;
        IgnoreCaseCheck.IsChecked = options.IgnoreCase;
        IgnoreEmptyLinesCheck.IsChecked = options.IgnoreEmptyLines;
        ScrollSyncCheck.IsChecked = options.ScrollSync;
        HorizontalScrollSyncCheck.IsChecked = options.HorizontalScrollSync;
        _recompareTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _recompareTimer.Tick += RecompareTimer_Tick;
        UpdateOptionSummary();
    }

    public event EventHandler? ResourcesReleased;
    public event EventHandler? StateChanged;
    public event EventHandler? OptionsChanged;
    public event EventHandler<DiffFilesDroppedEventArgs>? FilesDropped;
    public Func<string, string, Task>? FolderPathsRequested { get; set; }
    public event EventHandler? CloseRequested;
    public event EventHandler? CloseWorkspaceRequested;
    public event EventHandler<DiffTabCycleRequestedEventArgs>? CycleTabRequested;
    public event Action<double>? FontSizeRequested;
    public bool HasUnsavedChanges => _leftDirty || _rightDirty;
    public bool IsCompletelyEmpty => !_left.IsReady && !_right.IsReady && !HasUnsavedChanges;
    public bool LeftIsReady => _left.IsReady;
    public bool RightIsReady => _right.IsReady;
    public bool IsReady => _left.IsReady && _right.IsReady;
    public int DifferenceCount => _result?.Blocks.Count ?? 0;
    public string TabTitle
    {
        get
        {
            var name = IsCompletelyEmpty ? "새 비교" : $"{_left.DisplayName} ↔ {_right.DisplayName}";
            var count = IsReady && _result is not null ? $" ({DifferenceCount})" : string.Empty;
            return name + count + (HasUnsavedChanges ? " •" : string.Empty);
        }
    }

    public void RefreshSourceState()
    {
        if (IsLoaded && !_resourcesReleased) { CheckStaleSources(); RequestExternalChangeCheck(); }
    }

    public void DetachSourceDocuments(DiffWindowCallbacks callbacks, Func<Guid, bool> sourceHasUnsavedChanges)
    {
        Detach(true);
        Detach(false);
        _callbacks = callbacks;
        RefreshEndpointHeaders();
        CheckStaleSources();

        void Detach(bool left)
        {
            var endpoint = left ? _left : _right;
            if (endpoint.SourceDocumentId is not { } id) return;
            // A clean comparison can still be the only copy of an unsaved source document.
            var snapshot = _callbacks.GetSourceSnapshot(id);
            var dirty = sourceHasUnsavedChanges(id) || snapshot is null || snapshot.Text != endpoint.Text;
            var detached = new DiffEndpoint
            {
                Kind = endpoint.FilePath is null ? DiffEndpointKind.Scratch : DiffEndpointKind.File,
                DisplayName = endpoint.DisplayName, Text = endpoint.Text, FilePath = endpoint.FilePath,
                Encoding = endpoint.Encoding, HasByteOrderMark = endpoint.HasByteOrderMark,
                NewLine = endpoint.NewLine, IsReadOnly = endpoint.IsReadOnly,
                SourceFileLength = endpoint.SourceFileLength, SourceFileLastWriteUtc = endpoint.SourceFileLastWriteUtc,
                HasUnsavedSourceSnapshot = dirty
            };
            if (left) { _left = detached; _leftDirty |= dirty; }
            else { _right = detached; _rightDirty |= dirty; }
        }
    }

    public void ApplyAppearance(DiffAppearance appearance)
    {
        _appearance = appearance;
        if (!_initialized || !_isActive || _resourcesReleased) return;
        var palette = appearance.Palette ?? ThemePalette.Get(appearance.DarkTheme ? "Dark" : "Light");
        _leftEditor.ApplyAppearance(appearance.FontFamily, appearance.FontSize, palette, appearance.DpiScale);
        _rightEditor.ApplyAppearance(appearance.FontFamily, appearance.FontSize, palette, appearance.DpiScale);
        RebuildMergeGutter();
    }

    public void SetActive(bool active)
    {
        if (_isActive != active) ++_externalCheckGeneration;
        _isActive = active;
        if (!active) { CancelGutterUpdate(); _comparisonCancellation?.Cancel(); _inlineCancellation?.Cancel(); _recompareTimer.Stop(); return; }
        if (_initialized && _result is null && IsReady && _needsComparison) _ = CompareNowAsync();
        ApplyAppearance(_appearance);
        RebuildMergeGutter();
        RequestExternalChangeCheck();
    }

    internal void FocusLastEditor()
    {
        if (!_initialized || !_isActive || _resourcesReleased) return;
        (_lastFocusedEditor ?? _leftEditor).FocusEditor();
    }

    public void SetHighlightColor(string color)
    {
        _highlightColor = color;
        if (!_initialized || _resourcesReleased) return;
        _leftEditor.HighlightColor = color;
        _rightEditor.HighlightColor = color;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        _leftEditor = CreateEditor(_left);
        _rightEditor = CreateEditor(_right);
        LeftEditorContainer.Content = _leftEditor;
        RightEditorContainer.Content = _rightEditor;
        _leftEditor.RevisionChanged += LeftEditor_RevisionChanged;
        _rightEditor.RevisionChanged += RightEditor_RevisionChanged;
        _leftEditor.CaretChanged += Editor_CaretChanged;
        _rightEditor.CaretChanged += Editor_CaretChanged;
        _leftEditor.VerticalScrolled += LeftEditor_VerticalScrolled;
        _rightEditor.VerticalScrolled += RightEditor_VerticalScrolled;
        _leftEditor.HorizontalScrolled += LeftEditor_HorizontalScrolled;
        _rightEditor.HorizontalScrolled += RightEditor_HorizontalScrolled;
        _leftEditor.ShortcutRequested += Editor_ShortcutRequested;
        _rightEditor.ShortcutRequested += Editor_ShortcutRequested;
        _leftEditor.EditorFocused += SearchEditor_Focused;
        _rightEditor.EditorFocused += SearchEditor_Focused;
        RefreshEndpointHeaders();
        _leftEditor.FilesDropped += LeftEditor_FilesDropped;
        _rightEditor.FilesDropped += RightEditor_FilesDropped;
        RefreshReadyState();
        InitializeExternalChanges();
        if (IsReady) _ = CompareNowAsync();
    }

    private ScintillaEditorHost CreateEditor(DiffEndpoint endpoint)
    {
        var editor = new ScintillaEditorHost();
        editor.LoadUtf8(Encoding.UTF8.GetBytes(endpoint.Text));
        editor.SetNewLine(endpoint.NewLine);
        editor.IsReadOnly = endpoint.IsReadOnly;
        editor.HighlightColor = _highlightColor;
        editor.HighlightColorChanged += color => _callbacks.HighlightColorChanged?.Invoke(color);
        editor.HighlightFailed += message => StatusText.Text = message;
        editor.ApplyAppearance(_appearance.FontFamily, _appearance.FontSize,
            _appearance.Palette ?? ThemePalette.Get(_appearance.DarkTheme ? "Dark" : "Light"), _appearance.DpiScale);
        return editor;
    }

    private void LeftEditor_RevisionChanged(object? sender, EventArgs e)
    {
        if (_updatingEditors) return;
        _leftDirty = _leftEditor.IsModified || _left.HasUnsavedSourceSnapshot;
        PromoteTypedEndpoint(true);
        EditorChanged();
    }

    private void RightEditor_RevisionChanged(object? sender, EventArgs e)
    {
        if (_updatingEditors) return;
        _rightDirty = _rightEditor.IsModified || _right.HasUnsavedSourceSnapshot;
        PromoteTypedEndpoint(false);
        EditorChanged();
    }

    private void PromoteTypedEndpoint(bool left)
    {
        var endpoint = left ? _left : _right;
        if (endpoint.IsReady) return;
        var scratch = new DiffEndpoint
        {
            Kind = DiffEndpointKind.Scratch,
            DisplayName = left ? "왼쪽 직접 입력" : "오른쪽 직접 입력",
            Text = string.Empty, NewLine = endpoint.NewLine
        };
        if (left) _left = scratch; else _right = scratch;
        RefreshReadyState();
    }

    private void EditorChanged()
    {
        _mergeNextLine = null;
        _comparisonCancellation?.Cancel();
        RefreshEndpointHeaders();
        CheckStaleSources();
        _generation++;
        InvalidateDisplayedResult();
        _recompareTimer.Stop();
        _needsComparison = true;
        if (_isActive) _recompareTimer.Start();
        StatusText.Text = "입력이 끝나면 차이를 다시 계산합니다…";
    }

    private async void RecompareTimer_Tick(object? sender, EventArgs e)
    {
        _recompareTimer.Stop();
        await CompareNowAsync();
    }

    private async Task CompareNowAsync()
    {
        // Native shortcut callbacks may carry a WinForms synchronization context.
        // Keep comparison continuations on the owning WPF dispatcher.
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
        {
            await Dispatcher.InvokeAsync(CompareNowAsync).Task.Unwrap();
            return;
        }
        if (!_initialized || _resourcesReleased || !IsReady) return;
        _recompareTimer.Stop();
        _needsComparison = true;
        if (!_isActive) return;
        _comparisonCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _comparisonCancellation = cancellation;
        var generation = ++_generation;
        InvalidateDisplayedResult();
        BusyProgress.Visibility = Visibility.Visible;
        StatusText.Text = "차이를 계산하는 중…";
        var acquired = false;
        try
        {
            await _compareGate.WaitAsync(cancellation.Token);
            acquired = true;
            if (generation != _generation || _resourcesReleased) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            StatusText.Text = "왼쪽 비교 버퍼를 읽는 중…";
            var left = await CaptureSideAsync(true, cancellation.Token);
            StatusText.Text = "오른쪽 비교 버퍼를 읽는 중…";
            var right = await CaptureSideAsync(false, cancellation.Token);
            StatusText.Text = "줄 차이를 계산하는 중…";
            var snapshotMs = watch.ElapsedMilliseconds;
            var options = CurrentDiffOptions();
            var cachedLeftIndex = _leftIndex;
            var cachedRightIndex = _rightIndex;
            var computed = await Task.Run(() =>
            {
                var leftIndex = cachedLeftIndex is not null && cachedLeftIndex.Options == options
                    ? cachedLeftIndex : _diffEngine.CreateSnapshot(left, options, cancellation.Token);
                var rightIndex = cachedRightIndex is not null && cachedRightIndex.Options == options
                    ? cachedRightIndex : _diffEngine.CreateSnapshot(right, options, cancellation.Token);
                return (leftIndex, rightIndex, result: _diffEngine.CompareRanges(leftIndex, rightIndex, cancellation.Token));
            }, cancellation.Token);
            if (generation != _generation || _resourcesReleased || cancellation.IsCancellationRequested) return;
            _leftIndex = computed.leftIndex;
            _rightIndex = computed.rightIndex;
            var result = computed.result;
            if (generation != _generation || _resourcesReleased || cancellation.IsCancellationRequested) return;
            _result = result;
            _needsComparison = false;
            _currentBlockIndex = result.Blocks.Count == 0 ? -1 : 0;
            ApplyHighlights(result);
            RefreshResultState();
            CheckStaleSources();
            StatusText.Text += $" · 버퍼 {snapshotMs}ms · 비교 {watch.ElapsedMilliseconds - snapshotMs}ms";
            CompleteMergeNavigation();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (generation == _generation) StatusText.Text = $"비교 실패: {exception.Message}";
        }
        finally
        {
            if (acquired) _compareGate.Release();
            if (ReferenceEquals(_comparisonCancellation, cancellation)) _comparisonCancellation = null;
            if (generation == _generation) BusyProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void InvalidateDisplayedResult()
    {
        _inlineCancellation?.Cancel();
        _result = null;
        _inlineCache.Clear();
        RefreshDifferenceMap();
        _leftPainted = _rightPainted = default;
        _currentBlockIndex = -1;
        if (!_highlightClearScheduled)
        {
            _highlightClearScheduled = true;
            // TextChanged can run before Scintilla has finished updating its position map.
            // Invalidate merge commands now, then touch native highlights after the notification.
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                _highlightClearScheduled = false;
                if (_resourcesReleased || _result is not null) return;
                _leftEditor?.ClearDiffHighlights();
                _rightEditor?.ClearDiffHighlights();
            }));
        }
        foreach (var panel in _gutterPool) panel.Visibility = Visibility.Collapsed;
        foreach (var connector in _gutterConnections) connector.Visibility = Visibility.Collapsed;
        BlockRangeText.Text = "내용이 변경되었습니다. 비교가 끝나면 반영 범위가 표시됩니다.";
        PositionText.Text = "0 / 0";
        StatisticsText.Text = string.Empty;
        PreviousButton.IsEnabled = NextButton.IsEnabled = false;
        CopyAllLeftButton.IsEnabled = CopyAllRightButton.IsEnabled = CopyDifferenceButton.IsEnabled = false;
    }

    private DiffOptions CurrentDiffOptions() => new(
        IgnoreWhitespaceCheck.IsChecked == true,
        IgnoreCaseCheck.IsChecked == true,
        IgnoreEmptyLinesCheck.IsChecked == true);

    private void ApplyHighlights(TextDiffResult result)
    {
        PaintComparisonViewport();
    }

    private void RefreshResultState()
    {
        var count = _result?.Blocks.Count ?? 0;
        PositionText.Text = count == 0 ? "0 / 0" : $"{_currentBlockIndex + 1} / {count}";
        StatisticsText.Text = _result is null ? string.Empty : $"추가 {_result.AddedLines}  삭제 {_result.DeletedLines}  수정 {_result.ModifiedLines}";
        StatusText.Text = count == 0 ? "두 내용이 같습니다." : $"차이 {count}개";
        RefreshBlockRange();
        RefreshDifferenceMap();
        RefreshReadyState();
        RebuildMergeGutter();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => NavigateDifference(-1);

    internal static string DescribeRange(int startLine, int count) => count == 0
        ? startLine <= 1 ? "문서 시작 삽입 위치" : $"{startLine - 1}행 뒤 삽입 위치"
        : count == 1 ? $"{startLine}행" : $"{startLine}–{startLine + count - 1}행 ({count}행)";

    internal static string DescribeMerge(DiffBlock block, DiffSide sourceSide)
    {
        var source = sourceSide == DiffSide.Left ? "왼쪽" : "오른쪽";
        var target = sourceSide == DiffSide.Left ? "오른쪽" : "왼쪽";
        if (block.IsTerminalNewLineChange) return $"{source}의 파일 끝 개행 상태를 {target}에 반영";
        var sourceStart = sourceSide == DiffSide.Left ? block.LeftStartLine : block.RightStartLine;
        var sourceCount = sourceSide == DiffSide.Left ? block.LeftLineCount : block.RightLineCount;
        var targetStart = sourceSide == DiffSide.Left ? block.RightStartLine : block.LeftStartLine;
        var targetCount = sourceSide == DiffSide.Left ? block.RightLineCount : block.LeftLineCount;
        if (sourceCount == 0) return $"{target} {DescribeRange(targetStart, targetCount)} 삭제 ({source}에는 없는 내용)";
        if (targetCount == 0) return $"{source} {DescribeRange(sourceStart, sourceCount)} → {target} {DescribeRange(targetStart, 0)}에 추가";
        return $"{source} {DescribeRange(sourceStart, sourceCount)} → {target} {DescribeRange(targetStart, targetCount)}를 대체";
    }

    private void RefreshBlockRange()
    {
        if (_result is null || _currentBlockIndex < 0 || _currentBlockIndex >= _result.Blocks.Count)
        {
            BlockRangeText.Text = "선택된 차이가 없습니다.";
            return;
        }
        var block = _result.Blocks[_currentBlockIndex];
        BlockRangeText.Text = block.IsTerminalNewLineChange
            ? $"차이 {_currentBlockIndex + 1}: 파일 끝 개행 유무 차이"
            : $"차이 {_currentBlockIndex + 1}: 왼쪽 {DescribeRange(block.LeftStartLine, block.LeftLineCount)}  ↔  오른쪽 {DescribeRange(block.RightStartLine, block.RightLineCount)}";
        BlockRangeText.ToolTip = DescribeMerge(block, DiffSide.Right) + "\n" + DescribeMerge(block, DiffSide.Left) + "\n반영 후 Ctrl+Z로 되돌릴 수 있습니다.";
    }
    private void Next_Click(object sender, RoutedEventArgs e) => NavigateDifference(1);

    internal void NavigateDifference(int delta)
    {
        if (!_isActive || _resourcesReleased || _result is null || _result.Blocks.Count == 0) return;
        _currentBlockIndex = _currentBlockIndex < 0 ? 0 : (_currentBlockIndex + delta + _result.Blocks.Count) % _result.Blocks.Count;
        var block = _result.Blocks[_currentBlockIndex];
        _leftEditor.GoToLine(Math.Max(1, block.LeftStartLine));
        _rightEditor.GoToLine(Math.Max(1, block.RightStartLine));
        RefreshResultState();
    }

    private void MergeCurrent(DiffSide sourceSide)
    {
        if (_result is null || _currentBlockIndex < 0) return;
        var block = _result.Blocks[_currentBlockIndex];
        var target = sourceSide == DiffSide.Left ? _rightEditor : _leftEditor;
        if (target.IsReadOnly) { StatusText.Text = "대상이 읽기 전용이어서 병합할 수 없습니다."; return; }
        _mergeNextLine = MergeNextCheck.IsChecked == true ? sourceSide == DiffSide.Left ? block.LeftStartLine : block.RightStartLine : null;
        _mergeNextSide = sourceSide;
        var merged = _mergeService.ApplyBlock(_leftEditor.GetText(), _rightEditor.GetText(), block, sourceSide, _left.NewLine, _right.NewLine);
        ReplaceMergedSide(merged);
    }

    private void CopyAll(DiffSide sourceSide)
    {
        if (!_initialized || _resourcesReleased || !(sourceSide == DiffSide.Left ? _left.IsReady : _right.IsReady)) return;
        var target = sourceSide == DiffSide.Left ? _rightEditor : _leftEditor;
        if (target.IsReadOnly) { StatusText.Text = "대상이 읽기 전용이어서 복사할 수 없습니다."; return; }
        PromoteTypedEndpoint(sourceSide == DiffSide.Right);
        ReplaceMergedSide(_mergeService.ApplyAll(_leftEditor.GetText(), _rightEditor.GetText(), sourceSide, _left.NewLine, _right.NewLine));
    }

    private void ReplaceMergedSide(TextMergeResult merged)
    {
        var target = merged.ChangedSide == DiffSide.Left ? _leftEditor : _rightEditor;
        var text = merged.ChangedSide == DiffSide.Left ? merged.LeftText : merged.RightText;
        var previous = target.GetText();
        if (previous == text)
        {
            RefreshEndpointHeaders();
            StatusText.Text = "변경할 내용이 없습니다.";
            if (_result is null) _ = CompareNowAsync();
            return;
        }
        var leftTop = _leftEditor.FirstVisibleLine;
        var rightTop = _rightEditor.FirstVisibleLine;
        var leftOffset = _leftEditor.HorizontalOffset;
        var rightOffset = _rightEditor.HorizontalOffset;
        var selection = target.SelectionRange;
        _updatingEditors = true;
        _syncingScroll = true;
        try
        {
            // ReplaceTarget does not scroll the caret to the end as ReplaceSelection does.
            target.ReplaceRange(new EditorTextRange(0, previous.Length), text);
            var start = Math.Min(selection.Start, text.Length);
            var end = Math.Min(selection.End, text.Length);
            if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1])) start--;
            if (end > 0 && end < text.Length && char.IsLowSurrogate(text[end]) && char.IsHighSurrogate(text[end - 1])) end--;
            target.SetSelection(new EditorTextRange(start, end - start));
            if (merged.ChangedSide == DiffSide.Left) _leftDirty = true; else _rightDirty = true;
            _leftEditor.SetFirstVisibleLine(leftTop);
            _rightEditor.SetFirstVisibleLine(rightTop);
            _leftEditor.SetHorizontalOffset(leftOffset);
            _rightEditor.SetHorizontalOffset(rightOffset);
        }
        finally { _updatingEditors = false; _syncingScroll = false; }
        RefreshEndpointHeaders();
        _ = CompareNowAsync();
    }

    private void CopyAllToLeft_Click(object sender, RoutedEventArgs e) => CopyAll(DiffSide.Right);
    private void CopyAllToRight_Click(object sender, RoutedEventArgs e) => CopyAll(DiffSide.Left);

    private void RebuildMergeGutter()
    {
        if (!_isActive || !_initialized || _resourcesReleased || _gutterScheduled) return;
        _gutterScheduled = true;
        CompositionTarget.Rendering += RenderMergeGutter;
    }

    private void CancelGutterUpdate()
    {
        CompositionTarget.Rendering -= RenderMergeGutter;
        _gutterScheduled = false;
    }

    private void RenderMergeGutter(object? sender, EventArgs e)
    {
        CancelGutterUpdate();
        if (!_isActive || _resourcesReleased || _result is null || !IsVisible) return;
        PaintComparisonViewport();
        RefreshDifferenceMapViewport();
        _visibleBlocks.Clear();
        CollectVisibleBlocks(_leftEditor, true);
        CollectVisibleBlocks(_rightEditor, false);
        var used = 0;
        var occupied = new List<(double Top, double Bottom)>();
        foreach (var index in _visibleBlocks.OrderBy(i => i == _currentBlockIndex ? 0 : 1))
        {
            var block = _result.Blocks[index];
            var leftVisible = BlockVisible(block, _leftEditor, true);
            var editor = leftVisible ? _leftEditor : _rightEditor;
            var line = (leftVisible ? block.LeftStartLine : block.RightStartLine) - 1;
            var offset = editor.TranslatePoint(new System.Windows.Point(0, 0), MergeGutterCanvas).Y;
            var top = offset + editor.GetLineY(Math.Clamp(line, editor.FirstVisibleLine, Math.Max(0, editor.LineCount - 1)));
            var buttonSize = Math.Clamp(_appearance.FontSize * 1.4, 24, 32);
            if (top < 0 || top > MergeGutterCanvas.ActualHeight - buttonSize || occupied.Any(r => top < r.Bottom && top + buttonSize > r.Top)) continue;
            occupied.Add((top, top + buttonSize));
            if (used == _gutterPool.Count) _gutterPool.Add(CreateGutterButtons());
            var panel = _gutterPool[used++];
            panel.Visibility = Visibility.Visible;
            var connector = _gutterConnections[used - 1];
            var leftRange = GetVisibleBlockRange(block.LeftStartLine, block.LeftLineCount, _leftEditor);
            var rightRange = GetVisibleBlockRange(block.RightStartLine, block.RightLineCount, _rightEditor);
            var width = MergeGutterCanvas.ActualWidth;
            connector.Points = new PointCollection
            {
                new(0, leftRange.Top), new(width, rightRange.Top),
                new(width, rightRange.Bottom), new(0, leftRange.Bottom)
            };
            connector.Visibility = Visibility.Visible;
            connector.Opacity = index == _currentBlockIndex ? 0.22 : 0.08;
            connector.StrokeThickness = 1;
            var left = (WpfButton)panel.Children[0];
            var right = (WpfButton)panel.Children[1];
            left.MinHeight = right.MinHeight = 0;
            left.Height = right.Height = buttonSize;
            left.Width = right.Width = 24;
            left.Tag = right.Tag = index;
            left.ToolTip = DescribeMerge(block, DiffSide.Right) + "\nAlt+← · Ctrl+Z로 되돌리기";
            right.ToolTip = DescribeMerge(block, DiffSide.Left) + "\nAlt+→ · Ctrl+Z로 되돌리기";
            System.Windows.Automation.AutomationProperties.SetName(left, DescribeMerge(block, DiffSide.Right));
            System.Windows.Automation.AutomationProperties.SetName(right, DescribeMerge(block, DiffSide.Left));
            left.IsEnabled = !_leftEditor.IsReadOnly;
            right.IsEnabled = !_rightEditor.IsReadOnly;
            Canvas.SetTop(panel, top);
        }
        for (var index = used; index < _gutterPool.Count; index++)
        {
            _gutterPool[index].Visibility = Visibility.Collapsed;
            _gutterConnections[index].Visibility = Visibility.Collapsed;
        }
    }

    private (double Top, double Bottom) GetVisibleBlockRange(int start, int count, ScintillaEditorHost editor)
    {
        var offset = editor.TranslatePoint(new System.Windows.Point(0, 0), MergeGutterCanvas).Y;
        var line = Math.Clamp(start - 1, 0, Math.Max(0, editor.LineCount - 1));
        var first = Math.Min(editor.FirstVisibleLine, Math.Max(0, editor.LineCount - 2));
        var height = editor.LineCount > 1 ? Math.Abs(editor.GetLineY(first + 1) - editor.GetLineY(first)) : 18;
        var top = offset + editor.GetLineY(line);
        var bottom = top + (count == 0 ? 2 : Math.Max(1, count) * height);
        return (Math.Clamp(top, 0, MergeGutterCanvas.ActualHeight), Math.Clamp(bottom, 0, MergeGutterCanvas.ActualHeight));
    }

    private WpfStackPanel CreateGutterButtons()
    {
        var panel = new WpfStackPanel { Orientation = WpfOrientation.Horizontal };
        var connector = new System.Windows.Shapes.Polygon { IsHitTestVisible = false };
        connector.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        connector.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        System.Windows.Controls.Panel.SetZIndex(connector, -1);
        MergeGutterCanvas.Children.Add(connector);
        _gutterConnections.Add(connector);
        var left = CreateMergeArrowButton(toLeft: true);
        var right = CreateMergeArrowButton(toLeft: false);
        right.Margin = new Thickness(0);
        left.MouseEnter += GutterButton_MouseEnter;
        right.MouseEnter += GutterButton_MouseEnter;
        left.Click += MergeBlockToLeft_Click;
        right.Click += MergeBlockToRight_Click;
        panel.Children.Add(left); panel.Children.Add(right);
        Canvas.SetLeft(panel, 0);
        MergeGutterCanvas.Children.Add(panel);
        return panel;
    }

    private WpfButton CreateMergeArrowButton(bool toLeft)
    {
        var arrow = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(toLeft ? "M 13,2 L 7,8 L 13,14 M 7,8 L 21,8" : "M 15,2 L 21,8 L 15,14 M 7,8 L 21,8"),
            StrokeThickness = 1.3,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false
        };
        arrow.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(WpfButton.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(WpfButton), 1)
        });
        return new WpfButton
        {
            Style = (Style)FindResource("MergeArrowStyle"),
            Content = new Viewbox { Child = arrow, MaxWidth = 12, MaxHeight = 12, StretchDirection = StretchDirection.DownOnly },
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            ToolTip = toLeft ? "오른쪽 블록을 왼쪽으로 병합 (Alt+←)" : "왼쪽 블록을 오른쪽으로 병합 (Alt+→)"
        };
    }

    private void GutterButton_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        SelectTaggedBlock(sender);
        RefreshBlockRange();
        RebuildMergeGutter();
        if (sender is WpfButton button) StatusText.Text = button.ToolTip?.ToString()?.Split('\n')[0] ?? string.Empty;
    }

    private static bool BlockVisible(DiffBlock block, ScintillaEditorHost editor, bool left)
    {
        var first = editor.FirstVisibleLine + 1;
        var start = left ? block.LeftStartLine : block.RightStartLine;
        var count = left ? block.LeftLineCount : block.RightLineCount;
        return start <= first + editor.LinesOnScreen && start + Math.Max(1, count) > first;
    }

    private void CollectVisibleBlocks(ScintillaEditorHost editor, bool left)
    {
        var blocks = _result!.Blocks;
        var first = editor.FirstVisibleLine + 1;
        var last = first + editor.LinesOnScreen;
        var low = 0;
        var high = blocks.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            var block = blocks[middle];
            var end = left ? block.LeftStartLine + Math.Max(1, block.LeftLineCount) : block.RightStartLine + Math.Max(1, block.RightLineCount);
            if (end <= first) low = middle + 1; else high = middle;
        }
        for (var index = low; index < blocks.Count; index++)
        {
            var block = blocks[index];
            if ((left ? block.LeftStartLine : block.RightStartLine) > last) break;
            _visibleBlocks.Add(index);
        }
    }

    private void MergeBlockToLeft_Click(object sender, RoutedEventArgs e) { SelectTaggedBlock(sender); MergeCurrent(DiffSide.Right); }
    private void MergeBlockToRight_Click(object sender, RoutedEventArgs e) { SelectTaggedBlock(sender); MergeCurrent(DiffSide.Left); }
    private void SelectTaggedBlock(object sender) { if (sender is FrameworkElement { Tag: int index }) _currentBlockIndex = index; }
    private void MergeGutter_SizeChanged(object sender, SizeChangedEventArgs e) => RebuildMergeGutter();

    private void Editor_CaretChanged(object? sender, EventArgs e)
    {
        if (!_isActive || _result is null) return;
        var left = ReferenceEquals(sender, _leftEditor);
        var line = left ? _leftEditor.CurrentLine + 1 : _rightEditor.CurrentLine + 1;
        var blocks = _result.Blocks;
        var low = 0;
        var high = blocks.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if ((left ? blocks[middle].LeftStartLine : blocks[middle].RightStartLine) <= line) low = middle + 1;
            else high = middle;
        }
        if (low == 0) return;
        var candidate = blocks[low - 1];
        var end = left ? candidate.LeftStartLine + Math.Max(1, candidate.LeftLineCount) : candidate.RightStartLine + Math.Max(1, candidate.RightLineCount);
        if (line < end && _currentBlockIndex != candidate.Index)
        {
            _currentBlockIndex = candidate.Index;
            PositionText.Text = $"{candidate.Index + 1} / {blocks.Count}";
            RefreshBlockRange();
            RebuildMergeGutter();
        }
    }

    private void LeftEditor_VerticalScrolled(object? sender, EventArgs e) => SyncScroll(_leftEditor, _rightEditor, true);
    private void RightEditor_VerticalScrolled(object? sender, EventArgs e) => SyncScroll(_rightEditor, _leftEditor, false);

    private void SyncScroll(ScintillaEditorHost source, ScintillaEditorHost target, bool leftToRight)
    {
        if (!_isActive || _resourcesReleased || _syncingScroll) return;
        _mergeNextLine = null;
        if (ScrollSyncCheck.IsChecked == true && _result is not null)
        {
            var targetLine = Math.Clamp(MapScrollLine(source.FirstVisibleLine + 1, leftToRight) - 1, 0,
                Math.Max(0, target.LineCount - target.LinesOnScreen));
            if (target.FirstVisibleLine != targetLine)
            {
                _syncingScroll = true;
                try { target.ScrollToLine(targetLine); }
                finally { _syncingScroll = false; }
            }
        }
        InvalidateInlineViewport();
        RebuildMergeGutter();
    }

    private void LeftEditor_HorizontalScrolled(object? sender, EventArgs e) => SyncHorizontalScroll(_leftEditor, _rightEditor);
    private void RightEditor_HorizontalScrolled(object? sender, EventArgs e) => SyncHorizontalScroll(_rightEditor, _leftEditor);

    private void SyncHorizontalScroll(ScintillaEditorHost source, ScintillaEditorHost target)
    {
        if (!_isActive || _resourcesReleased || _syncingScroll || _updatingEditors) return;
        _mergeNextLine = null;
        if (HorizontalScrollSyncCheck.IsChecked != true) return;
        _syncingScroll = true;
        try { target.SetHorizontalOffset(source.HorizontalOffset); }
        finally { _syncingScroll = false; }
    }

    private int MapScrollLine(int sourceLine, bool leftToRight)
    {
        var anchors = _result?.ScrollAnchors;
        if (anchors is null || anchors.Count == 0) return sourceLine;
        int From(DiffLineAnchor item) => leftToRight ? item.LeftLineNumber : item.RightLineNumber;
        int To(DiffLineAnchor item) => leftToRight ? item.RightLineNumber : item.LeftLineNumber;
        var low = 0;
        var high = anchors.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (From(anchors[middle]) <= sourceLine) low = middle + 1; else high = middle;
        }
        var before = anchors[Math.Max(0, low - 1)];
        var after = anchors[Math.Min(anchors.Count - 1, low)];
        if (low == anchors.Count) return Math.Max(1, To(before) + sourceLine - From(before));
        if (low == 0) return Math.Max(1, To(after) + sourceLine - From(after));
        if (From(after) == From(before)) return To(before);
        var ratio = (sourceLine - From(before)) / (double)(From(after) - From(before));
        return Math.Max(1, (int)Math.Round(To(before) + ratio * (To(after) - To(before))));
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        UpdateOptionSummary();
        if (!IsLoaded) return;
        NotifyOptionsChanged();
        EditorChanged();
    }

    private void ScrollSync_Changed(object sender, RoutedEventArgs e) { UpdateOptionSummary(); if (IsLoaded) NotifyOptionsChanged(); }

    private void DisplayOption_Changed(object sender, RoutedEventArgs e) => UpdateOptionSummary();

    private void UpdateOptionSummary()
    {
        if (OptionsMenu is null || MergeNextCheck is null || HorizontalScrollSyncCheck is null) return;
        var count = (IgnoreWhitespaceCheck.IsChecked ? 1 : 0) + (IgnoreCaseCheck.IsChecked ? 1 : 0) +
            (IgnoreEmptyLinesCheck.IsChecked ? 1 : 0) + (!ScrollSyncCheck.IsChecked ? 1 : 0) +
            (MergeNextCheck.IsChecked ? 1 : 0) + (HorizontalScrollSyncCheck.IsChecked ? 1 : 0);
        OptionsMenu.Header = count == 0 ? "옵션" : $"옵션 · {count}";
    }

    private void ReadOnly_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _resourcesReleased || _updatingReadOnlyChecks) return;
        if (ReferenceEquals(sender, LeftReadOnlyCheck))
            _left.IsReadOnly = _leftEditor.IsReadOnly = LeftReadOnlyCheck.IsChecked == true;
        else if (ReferenceEquals(sender, RightReadOnlyCheck))
            _right.IsReadOnly = _rightEditor.IsReadOnly = RightReadOnlyCheck.IsChecked == true;
        RefreshEndpointHeaders();
        RebuildMergeGutter();
    }

    private void RefreshEndpointHeaders()
    {
        PathBar.RefreshPaths(_left.FilePath, _right.FilePath);
        LeftTitleText.Text = _left.DisplayName + (_leftDirty ? " •" : string.Empty);
        RightTitleText.Text = _right.DisplayName + (_rightDirty ? " •" : string.Empty);
        LeftMetaText.Text = DescribeEndpoint(_left);
        RightMetaText.Text = DescribeEndpoint(_right);
        _updatingReadOnlyChecks = true;
        try
        {
            LeftReadOnlyCheck.IsChecked = _left.IsReadOnly;
            RightReadOnlyCheck.IsChecked = _right.IsReadOnly;
        }
        finally { _updatingReadOnlyChecks = false; }
        ApplyLeftSourceButton.Visibility = _left.SourceDocumentId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        ApplyRightSourceButton.Visibility = _right.SourceDocumentId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        RefreshReadyState();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string DescribeEndpoint(DiffEndpoint endpoint) => endpoint.Kind switch
    {
        DiffEndpointKind.Empty => "직접 입력하거나 파일을 놓으세요",
        DiffEndpointKind.Scratch => "직접 입력 · 저장되지 않은 비교 버퍼",
        DiffEndpointKind.OpenDocument => endpoint.FilePath ?? "열린 문서",
        DiffEndpointKind.File => endpoint.FilePath ?? "파일",
        DiffEndpointKind.Clipboard => endpoint.IsReadOnly ? "클립보드 스냅샷 · 읽기 전용" : "클립보드 스냅샷 · 편집 가능",
        _ => "선택 영역 스냅샷 · 읽기 전용"
    };

    private void CopyDifference_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null || _currentBlockIndex < 0) return;
        var block = _result.Blocks[_currentBlockIndex];
        var menu = new ContextMenu();
        menu.Items.Add(CopyMenuItem("왼쪽 복사", BuildBlockText(block, true)));
        menu.Items.Add(CopyMenuItem("오른쪽 복사", BuildBlockText(block, false)));
        menu.Items.Add(CopyMenuItem("양쪽 복사", $"--- LEFT: {_left.DisplayName} ---\n{BuildBlockText(block, true)}\n--- RIGHT: {_right.DisplayName} ---\n{BuildBlockText(block, false)}"));
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private static MenuItem CopyMenuItem(string title, string text)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => WpfClipboard.SetText(text);
        return item;
    }

    private static string BuildBlockText(DiffBlock block, bool left) => string.Join('\n', block.Lines
        .Select(line => left ? line.LeftText : line.RightText).Where(text => text is not null));

    private void CheckStaleSources()
    {
        var leftStale = HasPendingExternalChange(true);
        var rightStale = HasPendingExternalChange(false);
        StaleBanner.Visibility = leftStale || rightStale ? Visibility.Visible : Visibility.Collapsed;
        ForceApplyStaleButton.Visibility =
            leftStale && _left.SourceDocumentId is not null || rightStale && _right.SourceDocumentId is not null
                ? Visibility.Visible : Visibility.Collapsed;
        StaleText.Text = leftStale && rightStale ? "좌우 원본 문서가 변경되었습니다." : leftStale ? "왼쪽 원본 문서가 변경되었습니다." : "오른쪽 원본 문서가 변경되었습니다.";
    }

    private void ApplyLeftSource_Click(object sender, RoutedEventArgs e) => _ = ApplyToSourceAsync(true, false);
    private void ApplyRightSource_Click(object sender, RoutedEventArgs e) => _ = ApplyToSourceAsync(false, false);

    private async Task<bool> ApplyToSourceAsync(bool left, bool force)
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            return await Dispatcher.InvokeAsync(() => ApplyToSourceAsync(left, force)).Task.Unwrap();
        ++_externalOperationCount;
        ++_externalCheckGeneration;
        try { return await ApplyToSourceCoreAsync(left, force); }
        finally { --_externalOperationCount; RequestExternalChangeCheck(); }
    }

    private async Task<bool> ApplyToSourceCoreAsync(bool left, bool force)
    {
        if (_resourcesReleased) return false;
        var endpoint = left ? _left : _right;
        var editor = left ? _leftEditor : _rightEditor;
        if (endpoint.SourceDocumentId is not { } id) return false;
        var revision = editor.ContentRevision;
        var applied = await _callbacks.ApplyToSourceAsync(id, editor.GetText(), endpoint.SourceRevision, force);
        return Dispatcher.Invoke(() =>
        {
            if (_resourcesReleased || !ReferenceEquals(endpoint, left ? _left : _right) || editor.ContentRevision != revision) return false;
            if (applied)
            {
                endpoint.SourceRevision = _callbacks.GetSourceRevision(id);
                if (left) _leftDirty = false; else _rightDirty = false;
                editor.MarkSaved();
                RefreshEndpointHeaders(); CheckStaleSources();
                StatusText.Text = "원본 탭에 반영했습니다. 디스크에는 아직 저장하지 않았습니다.";
            }
            else { CheckStaleSources(); StatusText.Text = "원본이 변경되어 반영하지 않았습니다."; }
            return applied;
        });
    }

    private async void ReloadStale_Click(object sender, RoutedEventArgs e)
    {
        await ReloadExternalChangesAsync();
    }

    private async void ForceApplyStale_Click(object sender, RoutedEventArgs e)
    {
        if (WpfMessageBox.Show(Window.GetWindow(this), "원본 탭의 최신 내용을 현재 Diff 내용으로 교체할까요?", "원본 강제 교체", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (_left.SourceDocumentId is { } leftId && _callbacks.GetSourceRevision(leftId) != _left.SourceRevision) await ApplyToSourceAsync(true, true);
        if (_right.SourceDocumentId is { } rightId && _callbacks.GetSourceRevision(rightId) != _right.SourceRevision) await ApplyToSourceAsync(false, true);
    }

    private void SaveLeft_Click(object sender, RoutedEventArgs e) => _ = SaveEndpointAsync(true);
    private void SaveRight_Click(object sender, RoutedEventArgs e) => _ = SaveEndpointAsync(false);
    private void ExtractLeft_Click(object sender, RoutedEventArgs e) => _ = _callbacks.CreateDocumentAsync($"{_left.DisplayName} 추출", _leftEditor.GetText());
    private void ExtractRight_Click(object sender, RoutedEventArgs e) => _ = _callbacks.CreateDocumentAsync($"{_right.DisplayName} 추출", _rightEditor.GetText());

    private Task<bool> SaveEndpointAsync(bool left) => SaveEndpointCoreAsync(left, false);
    private async Task<bool> SaveEndpointCoreAsync(bool left, bool saveAs)
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            return await Dispatcher.InvokeAsync(() => SaveEndpointCoreAsync(left, saveAs)).Task.Unwrap();
        if (_resourcesReleased) return false;
        ++_externalOperationCount;
        ++_externalCheckGeneration;
        // A later save needs the file stamp committed by the previous write on this side.
        var gate = left ? _leftSaveGate : _rightSaveGate;
        var endpoint = left ? _left : _right;
        var revision = (left ? _leftEditor : _rightEditor).ContentRevision;
        await gate.WaitAsync();
        try
        {
            if (_resourcesReleased || !ReferenceEquals(endpoint, left ? _left : _right)
                || revision != (left ? _leftEditor : _rightEditor).ContentRevision) return false;
            return await SaveEndpointUnmonitoredAsync(left, saveAs);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WpfMessageBox.Show(Window.GetWindow(this), exception.Message, "저장 실패", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally { gate.Release(); --_externalOperationCount; RequestExternalChangeCheck(); }
    }

    private async Task<bool> SaveEndpointUnmonitoredAsync(bool left, bool saveAs)
    {
        if (_resourcesReleased) return false;
        var endpoint = left ? _left : _right;
        var editor = left ? _leftEditor : _rightEditor;
        if (!saveAs && endpoint.SourceDocumentId is { } id)
        {
            if (!await ApplyToSourceAsync(left, false)) return false;
            return await _callbacks.SaveSourceAsync(id);
        }
        var destination = saveAs ? null : endpoint.FilePath;
        var expected = destination is null ? default : FileSyncStamp.Read(destination);
        if (destination is not null && HasExternalChange(endpoint, expected))
        {
            var choice = WpfMessageBox.Show(Window.GetWindow(this), "파일이 외부에서 변경되었습니다.\n\n예: 덮어쓰기   아니요: 다른 이름으로 저장", "외부 변경 감지", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (choice == MessageBoxResult.Cancel) return false;
            if (choice == MessageBoxResult.No) destination = null;
        }
        if (destination is null)
        {
            var dialog = new WpfSaveFileDialog { FileName = endpoint.DisplayName, Filter = "텍스트 파일|*.txt|모든 파일|*.*" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return false;
            destination = dialog.FileName;
            expected = FileSyncStamp.Read(destination);
        }
        var state = new DocumentState
        {
            FilePath = destination, Text = editor.GetText(), Encoding = endpoint.Encoding,
            HasByteOrderMark = endpoint.HasByteOrderMark, NewLine = endpoint.NewLine, IsModified = true
        };
        var revision = editor.ContentRevision;
        try
        {
            if (endpoint.IsMissingFolderFile && !File.Exists(destination))
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            await Task.Run(() => _fileService.SaveAsync(state, destination, expectedDestination: expected));
            return Dispatcher.Invoke(() =>
            {
                if (_resourcesReleased || !ReferenceEquals(endpoint, left ? _left : _right)) return false;
                if (saveAs && endpoint.SourceDocumentId is not null) { StatusText.Text = $"사본 저장됨: {destination} (원본 연결 유지)"; return true; }
                var info = new FileInfo(destination);
                endpoint.FilePath = info.FullName; endpoint.DisplayName = info.Name;
                endpoint.IsMissingFolderFile = false;
                endpoint.SourceFileLength = info.Length; endpoint.SourceFileLastWriteUtc = info.LastWriteTimeUtc;
                endpoint.Text = state.Text;
                if (editor.ContentRevision != revision)
                {
                    StatusText.Text = "저장 중 추가 편집한 내용은 아직 저장되지 않았습니다.";
                    return false;
                }
                editor.MarkSaved();
                endpoint.HasUnsavedSourceSnapshot = false;
                if (left) _leftDirty = false; else _rightDirty = false;
                RefreshEndpointHeaders(); StatusText.Text = $"저장됨: {destination}";
                return true;
            });
        }
        catch (Exception exception)
        {
            Dispatcher.Invoke(() => WpfMessageBox.Show(Window.GetWindow(this), exception.Message, "저장 실패", MessageBoxButton.OK, MessageBoxImage.Error));
            return false;
        }
    }

    private static bool HasExternalChange(DiffEndpoint endpoint, FileSyncStamp current)
    {
        if (endpoint.IsMissingFolderFile && endpoint.FilePath is { } missingPath) return current.Exists || Directory.Exists(missingPath);
        if (endpoint.FilePath is null || endpoint.SourceFileLength is null || endpoint.SourceFileLastWriteUtc is null) return false;
        return !current.Exists || current.Length != endpoint.SourceFileLength || current.LastWriteUtc != endpoint.SourceFileLastWriteUtc;
    }

    private void Editor_ShortcutRequested(object? sender, EditorShortcutEventArgs e)
    {
        if (!_isActive || _resourcesReleased || e.Handled) return;
        switch (e.Shortcut)
        {
            case EditorShortcut.Find: OpenFind(sender as ScintillaEditorHost); e.Handled = true; break;
            case EditorShortcut.Replace: OpenFind(sender as ScintillaEditorHost); ReplaceInputs.Visibility = Visibility.Visible; e.Handled = true; break;
            case EditorShortcut.FindNext: FindSide.SelectedIndex = ReferenceEquals(sender, _rightEditor) ? 1 : 0; FindInEditor(false); e.Handled = true; break;
            case EditorShortcut.FindPrevious: FindSide.SelectedIndex = ReferenceEquals(sender, _rightEditor) ? 1 : 0; FindInEditor(true); e.Handled = true; break;
            case EditorShortcut.DiffPrevious: NavigateDifference(-1); e.Handled = true; break;
            case EditorShortcut.DiffNext: NavigateDifference(1); e.Handled = true; break;
            case EditorShortcut.DiffRecompare: RequestComparison(); e.Handled = true; break;
            case EditorShortcut.MergeLeft: MergeCurrent(DiffSide.Right); e.Handled = true; break;
            case EditorShortcut.MergeRight: MergeCurrent(DiffSide.Left); e.Handled = true; break;
            case EditorShortcut.SaveDocumentAs: _ = SaveEndpointCoreAsync(ReferenceEquals(sender, _leftEditor), true); e.Handled = true; break;
            case EditorShortcut.SaveDocument: _ = SaveEndpointAsync(ReferenceEquals(sender, _leftEditor)); e.Handled = true; break;
            case EditorShortcut.CloseDocument: CloseRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case EditorShortcut.CloseWindow: if (FindBar.Visibility == Visibility.Visible) CloseFind_Click(this, new RoutedEventArgs()); else CloseWorkspaceRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case EditorShortcut.NextDocument: CycleTabRequested?.Invoke(this, new(1)); e.Handled = true; break;
            case EditorShortcut.PreviousDocument: CycleTabRequested?.Invoke(this, new(-1)); e.Handled = true; break;
            case EditorShortcut.Help: _callbacks.ShowHelp?.Invoke(); e.Handled = true; break;
            case EditorShortcut.ZoomIn: FontSizeRequested?.Invoke(_appearance.FontSize + 1); e.Handled = true; break;
            case EditorShortcut.ZoomOut: FontSizeRequested?.Invoke(_appearance.FontSize - 1); e.Handled = true; break;
            case EditorShortcut.ZoomReset: FontSizeRequested?.Invoke(11); e.Handled = true; break;
            case EditorShortcut.GoToLine: ((ScintillaEditorHost)sender!).ShowGoToLineDialog(); e.Handled = true; break;
        }
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (!_isActive || _resourcesReleased || e.Handled) return;
        var focused = _leftEditor?.IsEditorFocused == true ? _leftEditor : _rightEditor?.IsEditorFocused == true ? _rightEditor : null;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        { OpenFind(focused); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.H)
        { OpenFind(focused); ReplaceInputs.Visibility = Visibility.Visible; e.Handled = true; return; }
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && FindBar.Visibility == Visibility.Visible && !FindSide.IsDropDownOpen)
        { CloseFind_Click(this, e); e.Handled = true; return; }
        if (e.Key == Key.F3 && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift))
        { FindInEditor(Keyboard.Modifiers == ModifierKeys.Shift); e.Handled = true; return; }
        if (focused is not null && Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.OemPlus: case Key.Add: FontSizeRequested?.Invoke(_appearance.FontSize + 1); e.Handled = true; return;
                case Key.OemMinus: case Key.Subtract: FontSizeRequested?.Invoke(_appearance.FontSize - 1); e.Handled = true; return;
                case Key.D0: case Key.NumPad0: FontSizeRequested?.Invoke(11); e.Handled = true; return;
                case Key.G: focused.ShowGoToLineDialog(); e.Handled = true; return;
            }
        }
        if (Keyboard.Modifiers != ModifierKeys.Alt || FindSide.IsKeyboardFocusWithin || FindSide.IsDropDownOpen) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Up) { NavigateDifference(-1); e.Handled = true; }
        else if (key == Key.Down) { NavigateDifference(1); e.Handled = true; }
        else if (key == Key.Left) { MergeCurrent(DiffSide.Right); e.Handled = true; }
        else if (key == Key.Right) { MergeCurrent(DiffSide.Left); e.Handled = true; }
    }

    public DiffWindowOptions GetOptions() => new(
        IgnoreWhitespaceCheck.IsChecked == true, IgnoreCaseCheck.IsChecked == true,
        IgnoreEmptyLinesCheck.IsChecked == true, ScrollSyncCheck.IsChecked == true,
        HorizontalScrollSync: HorizontalScrollSyncCheck.IsChecked == true);

    public async Task<bool> RequestCloseAsync()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            return await Dispatcher.InvokeAsync(RequestCloseAsync).Task.Unwrap();
        ++_externalOperationCount;
        ++_externalCheckGeneration;
        try { return await RequestCloseCoreAsync(); }
        finally { --_externalOperationCount; RequestExternalChangeCheck(); }
    }

    private async Task<bool> RequestCloseCoreAsync()
    {
        if (!HasUnsavedChanges) return true;
        var choice = WpfMessageBox.Show(Window.GetWindow(this),
            $"'{TabTitle}'에서 수정한 내용을 저장할까요?\n\n예: 수정된 양쪽 저장   아니요: 버리기",
            "비교 탭 닫기", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return false;
        if (choice == MessageBoxResult.Yes)
        {
            if (_leftDirty && !await SaveEndpointAsync(true)) return false;
            if (_rightDirty && !await SaveEndpointAsync(false)) return false;
        }
        return true;
    }

    public void PauseComparisonForClose()
    {
        PauseExternalChanges();
        _comparisonCancellation?.Cancel();
        _recompareTimer.Stop();
        ++_generation;
    }

    public void ResumeComparisonAfterCloseCanceled()
    {
        ResumeExternalChanges();
        if (!_resourcesReleased && IsReady && _result is null) _recompareTimer.Start();
    }

    public void ReleaseResources()
    {
        if (_resourcesReleased) return;
        _resourcesReleased = true;
        StopExternalChanges();
        ClearSnapshotCache();
        _inlineCancellation?.Cancel();
        _comparisonCancellation?.Cancel();
        CancelGutterUpdate();
        _gutterPool.Clear();
        _gutterConnections.Clear();
        MergeGutterCanvas.Children.Clear();
        _generation++;
        _recompareTimer.Stop();
        _recompareTimer.Tick -= RecompareTimer_Tick;
        if (_leftEditor is not null) _leftEditor.ReleaseResources();
        if (_rightEditor is not null) _rightEditor.ReleaseResources();
        ResourcesReleased?.Invoke(this, EventArgs.Empty);
        ResourcesReleased = null;
    }

    public async Task<bool> SetEndpointAsync(bool left, DiffEndpoint endpoint, bool confirmReplacement = true)
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            return await Dispatcher.InvokeAsync(() => SetEndpointAsync(left, endpoint, confirmReplacement)).Task.Unwrap();
        ++_externalOperationCount;
        ++_externalCheckGeneration;
        try { return await SetEndpointCoreAsync(left, endpoint, confirmReplacement); }
        finally { --_externalOperationCount; RequestExternalChangeCheck(); }
    }

    private async Task<bool> SetEndpointCoreAsync(bool left, DiffEndpoint endpoint, bool confirmReplacement)
    {
        if (_resourcesReleased) return false;
        var dirty = left ? _leftDirty : _rightDirty;
        if (confirmReplacement && dirty)
        {
            var choice = WpfMessageBox.Show(Window.GetWindow(this),
                "이쪽 비교 버퍼에 저장하지 않은 변경이 있습니다. 저장한 뒤 소스를 바꿀까요?\n\n예: 저장   아니요: 버리기",
                "비교 소스 바꾸기", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (choice == MessageBoxResult.Cancel) return false;
            if (choice == MessageBoxResult.Yes && !await SaveEndpointAsync(left)) return false;
        }

        if (_resourcesReleased) return false;
        if (left) _left = endpoint; else _right = endpoint;
        if (_initialized)
        {
            var editor = left ? _leftEditor : _rightEditor;
            _updatingEditors = true;
            try
            {
                editor.IsReadOnly = false;
                editor.LoadUtf8(Encoding.UTF8.GetBytes(endpoint.Text));
                editor.SetNewLine(endpoint.NewLine);
                editor.IsReadOnly = endpoint.IsReadOnly;
                editor.MarkSaved();
            }
            finally { _updatingEditors = false; }
        }
        if (left) _leftDirty = false; else _rightDirty = false;
        _generation++;
        ClearSnapshotCache();
        InvalidateDisplayedResult();
        RefreshEndpointHeaders();
        if (IsReady) await CompareNowAsync();
        if (endpoint.Kind == DiffEndpointKind.File && !endpoint.IsMissingFolderFile)
            PathBar.RememberPaths(endpoint.FilePath);
        return true;
    }

    public static async Task<DiffEndpoint> LoadFileEndpointAsync(string path)
    {
        var before = FileSyncStamp.Read(path);
        var state = await new DocumentFileService().LoadAsync(path);
        if (FileSyncStamp.Read(path) != before)
            throw new IOException("비교 파일을 읽는 중 내용이 변경되었습니다. 다시 열어 주세요.");
        var info = new FileInfo(path);
        return new DiffEndpoint
        {
            Kind = DiffEndpointKind.File, DisplayName = info.Name, Text = state.Text,
            FilePath = info.FullName, Encoding = state.Encoding, HasByteOrderMark = state.HasByteOrderMark,
            NewLine = state.NewLine, SourceFileLength = before.Length, SourceFileLastWriteUtc = before.LastWriteUtc
        };
    }

    private void RefreshReadyState()
    {
        if (LeftDropZone is null || RightDropZone is null) return;
        LeftDropZone.Visibility = _left.IsReady ? Visibility.Collapsed : Visibility.Visible;
        RightDropZone.Visibility = _right.IsReady ? Visibility.Collapsed : Visibility.Visible;
        PreviousButton.IsEnabled = NextButton.IsEnabled = IsReady && _result is { Blocks.Count: > 0 };
        CopyAllLeftButton.IsEnabled = _initialized && _right.IsReady && !_leftEditor.IsReadOnly;
        CopyAllRightButton.IsEnabled = _initialized && _left.IsReady && !_rightEditor.IsReadOnly;
        CopyDifferenceButton.IsEnabled = IsReady && _result is not null && _result.Blocks.Count > 0;
        if (!IsReady) { StatusText.Text = "좌우 비교 소스를 선택하세요."; BusyProgress.Visibility = Visibility.Collapsed; }
    }

    private void NotifyOptionsChanged() => OptionsChanged?.Invoke(this, EventArgs.Empty);

    private static bool TryGetDroppedFiles(System.Windows.DragEventArgs e, out IReadOnlyList<string> paths)
    {
        paths = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) && e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] items
            ? items : Array.Empty<string>();
        return paths.Count > 0;
    }

    private void Root_DragOver(object sender, System.Windows.DragEventArgs e) { e.Effects = TryGetDroppedFiles(e, out _) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None; e.Handled = true; }
    private void Root_Drop(object sender, System.Windows.DragEventArgs e) { if (TryGetDroppedFiles(e, out var paths)) FilesDropped?.Invoke(this, new(paths)); e.Handled = true; }
    private void Left_DragOver(object sender, System.Windows.DragEventArgs e) => Root_DragOver(sender, e);
    private void Right_DragOver(object sender, System.Windows.DragEventArgs e) => Root_DragOver(sender, e);
    private async void Left_Drop(object sender, System.Windows.DragEventArgs e) { if (TryGetDroppedFiles(e, out var paths)) await LoadDroppedSideAsync(true, paths); e.Handled = true; }
    private async void Right_Drop(object sender, System.Windows.DragEventArgs e) { if (TryGetDroppedFiles(e, out var paths)) await LoadDroppedSideAsync(false, paths); e.Handled = true; }

    private async Task LoadDroppedSideAsync(bool left, IReadOnlyList<string> paths)
    {
        if (paths.Count != 1) { FilesDropped?.Invoke(this, new(paths)); return; }
        if (Directory.Exists(paths[0])) { await OpenFolderPathAsync(left, paths[0]); return; }
        BusyProgress.Visibility = Visibility.Visible;
        StatusText.Text = $"{(left ? "왼쪽" : "오른쪽")} 파일을 불러오는 중…";
        try { await SetEndpointAsync(left, await LoadFileEndpointAsync(paths[0])); }
        catch (Exception exception) { StatusText.Text = $"파일을 열지 못했습니다: {exception.Message}"; }
        finally { BusyProgress.Visibility = Visibility.Collapsed; }
    }

    private async Task ChooseFileAsync(bool left)
    {
        var dialog = new WpfOpenFileDialog { Filter = "텍스트 파일|*.txt;*.log;*.csv;*.json;*.xml|모든 파일|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        BusyProgress.Visibility = Visibility.Visible;
        StatusText.Text = $"{(left ? "왼쪽" : "오른쪽")} 파일을 불러오는 중…";
        try { await SetEndpointAsync(left, await LoadFileEndpointAsync(dialog.FileName)); }
        catch (Exception exception) { StatusText.Text = $"파일을 열지 못했습니다: {exception.Message}"; }
        finally { BusyProgress.Visibility = Visibility.Collapsed; }
    }

    private async Task LoadPathAsync(bool left)
    {
        var path = ComparisonPathBar.NormalizePath((left ? PathBar.LeftInput : PathBar.RightInput).Text);
        if (string.IsNullOrWhiteSpace(path)) { StatusText.Text = "불러올 파일 경로를 입력하세요."; return; }
        if (Directory.Exists(path)) { await OpenFolderPathAsync(left, path); return; }
        BusyProgress.Visibility = Visibility.Visible;
        try
        {
            if (!await SetEndpointAsync(left, await LoadFileEndpointAsync(path)))
                (left ? PathBar.LeftInput : PathBar.RightInput).Text = (left ? _left : _right).FilePath ?? "";
        }
        catch (Exception exception) { StatusText.Text = $"파일을 열지 못했습니다: {exception.Message}"; }
        finally { BusyProgress.Visibility = Visibility.Collapsed; }
    }

    private Task OpenFolderPathAsync(bool left, string path)
    {
        var other = ComparisonPathBar.NormalizePath((left ? PathBar.RightInput : PathBar.LeftInput).Text);
        if (!Directory.Exists(other)) other = "";
        return FolderPathsRequested?.Invoke(left ? path : other, left ? other : path) ?? Task.CompletedTask;
    }

    private void LeftEditor_FilesDropped(IReadOnlyList<string> paths) => _ = LoadDroppedSideAsync(true, paths);
    private void RightEditor_FilesDropped(IReadOnlyList<string> paths) => _ = LoadDroppedSideAsync(false, paths);

    private void ChooseDocument(bool left, FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        foreach (var snapshot in _callbacks.GetOpenDocuments?.Invoke() ?? [])
        {
            var item = new MenuItem { Header = snapshot.DisplayName, Tag = snapshot };
            item.Click += async (_, _) => await SetEndpointAsync(left, SnapshotToEndpoint((DiffSourceSnapshot)item.Tag));
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "열린 문서가 없습니다", IsEnabled = false });
        menu.IsOpen = true;
    }

    private static DiffEndpoint SnapshotToEndpoint(DiffSourceSnapshot value) => new()
    {
        Kind = DiffEndpointKind.OpenDocument, DisplayName = value.DisplayName, Text = value.Text,
        FilePath = value.FilePath, Encoding = value.Encoding, HasByteOrderMark = value.HasByteOrderMark,
        NewLine = value.NewLine, SourceDocumentId = value.SourceDocumentId, SourceRevision = value.Revision
    };

    private Task UseClipboardAsync(bool left)
    {
        if (!WpfClipboard.ContainsText()) { StatusText.Text = "클립보드에 텍스트가 없습니다."; return Task.CompletedTask; }
        return SetEndpointAsync(left, new DiffEndpoint { Kind = DiffEndpointKind.Clipboard, DisplayName = "클립보드", Text = WpfClipboard.GetText(), IsReadOnly = true });
    }

    private async void ChooseLeftFile_Click(object sender, RoutedEventArgs e) => await ChooseFileAsync(true);
    private async void ChooseRightFile_Click(object sender, RoutedEventArgs e) => await ChooseFileAsync(false);
    private void ChooseLeftDocument_Click(object sender, RoutedEventArgs e) => ChooseDocument(true, (FrameworkElement)sender);
    private void ChooseRightDocument_Click(object sender, RoutedEventArgs e) => ChooseDocument(false, (FrameworkElement)sender);
    private async void UseLeftClipboard_Click(object sender, RoutedEventArgs e) => await UseClipboardAsync(true);
    private async void UseRightClipboard_Click(object sender, RoutedEventArgs e) => await UseClipboardAsync(false);

    private void LeftSourceMenu_Click(object sender, RoutedEventArgs e) => ShowSourceMenu(true, (FrameworkElement)sender);
    private void RightSourceMenu_Click(object sender, RoutedEventArgs e) => ShowSourceMenu(false, (FrameworkElement)sender);

    private void ShowSourceMenu(bool left, FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        var file = new MenuItem { Header = "파일 선택…" };
        file.Click += async (_, _) => await ChooseFileAsync(left);
        var document = new MenuItem { Header = "열린 문서" };
        document.Click += (_, _) => ChooseDocument(left, document);
        var clipboard = new MenuItem { Header = "클립보드" };
        clipboard.Click += async (_, _) => await UseClipboardAsync(left);
        var clear = new MenuItem { Header = "비우기" };
        clear.Click += async (_, _) => await SetEndpointAsync(left, DiffEndpoint.Empty(left ? "왼쪽" : "오른쪽"));
        menu.Items.Add(file); menu.Items.Add(document); menu.Items.Add(clipboard);
        menu.Items.Add(new Separator()); menu.Items.Add(clear);
        menu.IsOpen = true;
    }
}




