using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MyTextEditor.Controls;
using MyTextEditor.Core;
using MyTextEditor.Core.Models;
using MyTextEditor.Models;
using MyTextEditor.Services;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using Cursors = System.Windows.Input.Cursors;
using DpiChangedEventArgs = System.Windows.DpiChangedEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using Mouse = System.Windows.Input.Mouse;
using FontFamily = System.Windows.Media.FontFamily;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using ListBox = System.Windows.Controls.ListBox;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using TextBox = System.Windows.Controls.TextBox;
using TabControl = System.Windows.Controls.TabControl;

namespace MyTextEditor;

public partial class MainWindow : Window
{
    private readonly DocumentFileService _fileService = new();
    private readonly TextSearchEngine _searchEngine = new();
    private readonly TextTransformService _transformService = new();
    private readonly UserSettings _settings;
    private readonly Dictionary<(DocumentViewModel Document, long Revision), SearchSnapshot> _searchSnapshots = [];
    private readonly HashSet<DocumentViewModel> _savingDocuments = [];
    private readonly HashSet<DocumentViewModel> _closingDocuments = [];
    private string? _pendingTransformedText;
    private DocumentViewModel? _resultDocument;
    private long _resultSourceRevision;
    private bool _resultInvalidated;
    private bool _allowClose;
    private bool _closingInProgress;
    private bool _closingAllDocuments;
    private IReadOnlyList<TextChangePreview> _allPreviewRows = [];
    private string _settingsSnapshot;
    private readonly DispatcherTimer _settingsSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _settingsReady;
    private static readonly ToolDescriptor[] TextTools =
    [
        new(TextToolIds.RemoveBefore, "기준 앞 텍스트 삭제", 0), new(TextToolIds.RemoveAfter, "기준 뒤 텍스트 삭제", 1),
        new(TextToolIds.RemoveBetween, "두 기준 사이 삭제", 2), new(TextToolIds.KeepBetween, "두 기준 사이만 남기기", 3),
        new(TextToolIds.RemoveCharactersLeft, "왼쪽 글자 수만큼 삭제", 4), new(TextToolIds.RemoveCharactersRight, "오른쪽 글자 수만큼 삭제", 5),
        new(TextToolIds.AddPrefix, "각 줄 앞에 텍스트 추가", 6), new(TextToolIds.AddSuffix, "각 줄 뒤에 텍스트 추가", 7),
        new(TextToolIds.SplitByDelimiter, "구분자로 줄 나누기", 8), new(TextToolIds.JoinLines, "여러 줄을 한 줄로 합치기", 9),
        new(TextToolIds.AddLineNumbers, "줄 번호 추가", 10), new(TextToolIds.RemoveLineNumbers, "줄 번호 제거", 11),
        new(TextToolIds.RemoveLinesContaining, "특정 텍스트 포함 줄 삭제"), new(TextToolIds.Replace, "일괄 치환"),
        new(TextToolIds.RemoveDuplicateLines, "중복 줄 제거", QuickOperation: "Duplicate"),
        new(TextToolIds.RemoveBlankLines, "빈 줄 모두 제거", QuickOperation: "Blank"),
        new(TextToolIds.CollapseBlankLines, "연속 빈 줄을 한 줄로", QuickOperation: "Collapse"),
        new(TextToolIds.TrimWhitespace, "줄 공백 정리", QuickOperation: "Whitespace"),
    ];

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];
    public ObservableCollection<SearchResultSession> SearchSessions { get; } = [];
    public TransformPreviewList PreviewRows { get; private set; } = new([], null);

    private DocumentViewModel? CurrentDocument => ActiveDocumentTabs.SelectedItem as DocumentViewModel;
    private ScintillaEditorHost? CurrentEditor => CurrentDocument?.Editor;

    public MainWindow() : this(createDocument: true) { }

    internal MainWindow(bool createDocument)
    {
        InitializeComponent();
        UpdateTransformDescription();
        DataContext = this;
        InitializeDocumentPanes();
        var loadResult = SettingsService.LoadWithResult();
        _settings = loadResult.Settings;
        _settingsSnapshot = loadResult.NeedsSave ? string.Empty : JsonSerializer.Serialize(_settings);
        Width = Math.Max(MinWidth, _settings.WindowWidth);
        Height = Math.Max(MinHeight, _settings.WindowHeight);
        RestoreWindowPlacement();
        ToolColumn.Width = new GridLength(Math.Max(280, _settings.ToolPanelWidth));
        ResultRow.Height = new GridLength(Math.Max(120, _settings.ResultPanelHeight));
        Resources["EditorFontFamily"] = new FontFamily(_settings.EditorFontFamily);
        Resources["EditorFontSize"] = _settings.EditorFontSize;
        ApplyTheme(_settings.Theme);
        LoadInstalledFonts();
        SelectComboItem(FontFamilyCombo, _settings.EditorFontFamily);
        SelectComboItem(OverflowFontFamilyCombo, _settings.EditorFontFamily);
        SyncFontSizeInputs();
        RestorePanelVisibility();
        BuildRecentFilesMenu();

        UpdateConditionSummary();
        RenderFavoriteTools();
        _settingsSaveTimer.Tick += (_, _) => { _settingsSaveTimer.Stop(); SaveSettings(false); };
        _settingsReady = true;
        InitializeFileSync();
        InitializePanelInteraction();
        LocationChanged += (_, _) => MarkSettingsDirty();
        StateChanged += (_, _) => MarkSettingsDirty();
        if (createDocument) NewDocument();
        if (loadResult.Error is not null)
            Dispatcher.BeginInvoke(() => StatusMessage.Text = $"설정을 불러오지 못해 기본값을 사용했습니다: {loadResult.Error.Message}");
        else if (loadResult.NeedsSave)
            Dispatcher.BeginInvoke(() =>
            {
                if (!_settingsReady) return;
                var saved = SaveSettings(false);
                if (saved && loadResult.RemovedLegacySearchCount > 0)
                    StatusMessage.Text = $"새 검색 방식으로 바꿀 수 없는 검색 기록 {loadResult.RemovedLegacySearchCount:N0}개를 정리했습니다.";
            });
    }

    private void New_Click(object sender, RoutedEventArgs e) => NewDocument();

    private void NewDocument(string text = "", string? title = null)
    {
        if (_windowClosed || _closingInProgress || _closingAllDocuments) return;
        var editor = new ScintillaEditorHost();
        var document = new DocumentViewModel { Editor = editor };
        if (!string.IsNullOrWhiteSpace(title)) document.FilePath = title;
        ConfigureEditor(document);
        editor.SetNewLine(document.NewLine);
        editor.LoadUtf8(ReadOnlyMemory<byte>.Empty);
        if (text.Length > 0) editor.ReplaceAll(text);
        Documents.Add(document);
        document.IsModified = text.Length > 0;
        SelectDocument(document);
        EmptyDocumentState.Visibility = Visibility.Collapsed;
        StatusMessage.Text = "새 문서를 만들었습니다.";
        FocusCurrentDocumentAfterLayout();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "텍스트 파일 열기",
            Filter = "텍스트 파일|*.txt;*.log;*.csv;*.md;*.json;*.xml;*.yaml;*.yml|모든 파일|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        await OpenFilesAsync(dialog.FileNames);
    }

    private async Task OpenFileAsync(string filePath) => await OpenFilesAsync([filePath]);

    public async Task OpenStartupFilesAsync(IEnumerable<string> paths)
    {
        var placeholder = Documents.Count == 1 && Documents[0].FilePath is null && !Documents[0].IsModified ? Documents[0] : null;
        await OpenFilesAsync(paths);
        if (placeholder is not null && Documents.Count > 1 && !placeholder.IsModified) RemoveDocument(placeholder);
    }

    private readonly SemaphoreSlim _fileOpenGate = new(1, 1);
    private int _pendingFileOpens;

    private async Task OpenFilesAsync(IEnumerable<string> paths)
        => await OpenFilesOrderedAsync(paths, null);

    private async Task OpenFilesOrderedAsync(IEnumerable<string> paths, FileOpenRequest? request)
    {
        if (_windowClosed || _closingInProgress || _closingAllDocuments || _documentTransferRunning) return;
        var files = paths.ToArray();
        _pendingFileOpens++;
        try
        {
            await _fileOpenGate.WaitAsync();
            try { if (!_windowClosed && !_closingInProgress && !_closingAllDocuments) await OpenFilesBatchAsync(files, request); }
            finally { _fileOpenGate.Release(); }
        }
        finally { _pendingFileOpens--; }
    }

    private async Task OpenFilesBatchAsync(IEnumerable<string> paths, FileOpenRequest? request)
    {
        var uniquePaths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ignoredFolders = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) { ignoredFolders++; continue; }
            try
            {
                var fullPath = Path.GetFullPath(path);
                if (seen.Add(fullPath)) uniquePaths.Add(fullPath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException) { }
        }
        if (uniquePaths.Count == 0)
        {
            StatusMessage.Text = ignoredFolders > 0 ? "폴더는 열지 않았습니다. 파일을 놓아 주세요." : "열 수 있는 파일이 없습니다.";
            return;
        }

        var focusGeneration = _documentFocusGeneration;
        var errors = new List<string>();
        var stopwatch = Stopwatch.StartNew();
        DocumentViewModel? lastOpened = null;
        var filesWithReplacements = 0;
        long openedBytes = 0;
        Mouse.OverrideCursor = Cursors.Wait;
        StatusMessage.Text = $"{uniquePaths.Count:N0}개 파일을 여는 중…";
        try
        {
            foreach (var filePath in uniquePaths)
            {
                try
                {
                    StatusMessage.Text = $"파일 여는 중: {Path.GetFileName(filePath)}";
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    var wasOpen = Documents.Any(document => string.Equals(document.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                    lastOpened = await OpenFileCoreAsync(filePath, selectDocument: false);
                    if (lastOpened.HasDecodingReplacements) filesWithReplacements++;
                    if (request is not null && !wasOpen) OrderExternalTab(lastOpened, request, uniquePaths.IndexOf(filePath));
                    openedBytes += new FileInfo(filePath).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    errors.Add($"{Path.GetFileName(filePath)}: {exception.Message}");
                }
            }
        }
        finally
        {
            if (lastOpened is not null)
            {
                SelectDocument(lastOpened);
                if (focusGeneration == _documentFocusGeneration) FocusCurrentDocumentAfterLayout();
            }
            stopwatch.Stop();
            Mouse.OverrideCursor = null;
        }
        StatusMessage.Text = errors.Count == 0
            ? $"{uniquePaths.Count:N0}개 · {FormatFileSize(openedBytes)} · {stopwatch.Elapsed.TotalSeconds:F2}초" + (ignoredFolders > 0 ? $" · 폴더 {ignoredFolders:N0}개 제외" : string.Empty)
            : $"{uniquePaths.Count - errors.Count:N0}개 · {FormatFileSize(openedBytes)} · {stopwatch.Elapsed.TotalSeconds:F2}초 · 실패 {errors.Count:N0}개";
        if (filesWithReplacements > 0)
            StatusMessage.Text += $" · {filesWithReplacements:N0}개 파일에서 읽을 수 없는 문자를 �로 표시했습니다.";
        if (errors.Count > 0)
            MessageBox.Show(this, $"일부 파일을 열 수 없습니다.\n\n{string.Join("\n", errors.Take(12))}", "파일 열기", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static string FormatFileSize(long bytes) => bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024d:F1}MB" : bytes >= 1024 ? $"{bytes / 1024d:F1}KB" : $"{bytes}B";

    private async Task<DocumentViewModel> OpenFileCoreAsync(string filePath, bool selectDocument = true)
    {
        var alreadyOpen = Documents.FirstOrDefault(item => string.Equals(item.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (alreadyOpen is not null) { if (selectDocument) SelectDocument(alreadyOpen); return alreadyOpen; }
        var fileSyncStamp = await ReadFileSyncStampAsync(filePath);
        // Encoding validation can finish synchronously for cached files; keep that work off the UI thread.
        var buffer = await Task.Run(() => _fileService.LoadBufferAsync(filePath));
        var editor = new ScintillaEditorHost();
        var document = new DocumentViewModel
        {
            Editor = editor,
            FilePath = buffer.FilePath,
            Encoding = buffer.OriginalEncoding,
            HasByteOrderMark = buffer.HasByteOrderMark,
            HasDecodingReplacements = buffer.HasDecodingReplacements,
            NewLine = buffer.NewLine,
            IsModified = false
        };
        document.AcceptEncodingChanges();
        editor.SetNewLine(document.NewLine);
        editor.LoadUtf8(buffer.Utf8Buffer);
        ConfigureEditor(document);
        Documents.Add(document);
        if (selectDocument) SelectDocument(document);
        AddRecentFile(filePath);
        TrackFileSyncDocument(document, fileSyncStamp);
        return document;
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveDocumentAsync(CurrentDocument, false);
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveDocumentAsync(CurrentDocument, true);

    private Task<bool> SaveDocumentAsync(DocumentViewModel? document, bool saveAs) => SaveDocumentCoreAsync(document, saveAs);

    private async Task<bool> SaveDocumentCoreAsync(DocumentViewModel? document, bool saveAs, bool allowEncodingReload = false, bool allowClosing = false)
    {
        if (document is null) return true;
        if (_windowClosed || _documentTransferRunning || !Documents.Contains(document)) return false;
        if (!allowClosing && (_closingInProgress || _closingAllDocuments || _closingDocuments.Contains(document))) return false;
        if (!allowEncodingReload && _encodingReloads.Contains(document))
        {
            StatusMessage.Text = $"{document.DisplayName} 파일을 인코딩으로 다시 여는 중입니다.";
            return false;
        }
        if (!_savingDocuments.Add(document))
        {
            StatusMessage.Text = $"{document.DisplayName} 파일을 이미 저장하고 있습니다.";
            return false;
        }

        try
        {
            var path = document.FilePath;
            if (saveAs || string.IsNullOrWhiteSpace(path))
            {
                var dialog = new SaveFileDialog
                {
                    Title = "다른 이름으로 저장",
                    FileName = document.FilePath is null ? "새 문서.txt" : document.DisplayName,
                    Filter = "텍스트 파일|*.txt|로그 파일|*.log|마크다운|*.md|모든 파일|*.*"
                };
                if (dialog.ShowDialog(this) != true) return false;
                path = dialog.FileName;
            }

            FileSyncStamp expected;
            try { expected = await ReadFileSyncStampAsync(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StatusMessage.Text = $"저장할 파일의 상태를 확인하지 못했습니다. {exception.Message}";
                return false;
            }
            var sameFile = string.Equals(path, document.FilePath, StringComparison.OrdinalIgnoreCase);
            if (sameFile && (_fileSyncStates.TryGetValue(document, out var tracked)
                ? tracked.Stamp != expected : document.RecoveryModified && expected.Exists))
            {
                var reason = !expected.Exists ? "원본 파일이 이동되거나 삭제되었습니다."
                    : document.RecoveryModified ? "복구한 문서와 디스크의 내용이 다를 수 있습니다."
                    : "파일을 연 뒤 다른 프로그램이나 창에서 원본을 변경했습니다.";
                var action = expected.Exists ? "디스크의 파일을 덮어쓸까요?" : "원래 위치에 파일을 다시 만들까요?";
                if (MessageBox.Show(this, $"‘{document.DisplayName}’\n{reason}\n\n현재 편집 내용으로 {action}\n두 내용을 모두 보관하려면 ‘아니요’를 누른 뒤 다른 이름으로 저장하세요.",
                    "저장 전 원본 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    StatusMessage.Text = "저장을 취소했습니다. 다른 이름으로 저장하려면 Ctrl+Shift+S를 누르세요.";
                    return false;
                }
            }
            if (document.HasDecodingReplacements && sameFile)
            {
                var answer = MessageBox.Show(this, "파일을 열 때 읽을 수 없는 문자를 �로 표시했습니다.\n\n저장하면 원본 바이트를 잃을 수 있습니다. 원본 파일에 덮어쓸까요?", "문자 인코딩", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return false;
            }

            var savedRevision = document.ContentRevision;
            var state = ToCoreDocument(document);
            try
            {
                await Task.Run(() => _fileService.SaveAsync(state, path, expectedDestination: expected));
            }
            catch (DocumentEncodingException exception)
            {
                var answer = MessageBox.Show(this, $"{exception.Message}\n\nUTF-8로 저장할까요?", "문자 인코딩", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes) return false;
                state.Encoding = new UTF8Encoding(false, true);
                state.HasByteOrderMark = false;
                try
                {
                    await Task.Run(() => _fileService.SaveAsync(state, path, expectedDestination: expected));
                }
                catch (Exception retryException) when (retryException is IOException or UnauthorizedAccessException or DocumentEncodingException)
                {
                    MessageBox.Show(this, $"UTF-8로도 파일을 저장할 수 없습니다.\n\n{retryException.Message}", "저장", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"파일을 저장할 수 없습니다.\n\n{exception.Message}", "저장", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }

            document.FilePath = state.FilePath;
            document.Encoding = state.Encoding;
            document.HasByteOrderMark = state.HasByteOrderMark;
            document.HasDecodingReplacements = false;
            document.AcceptEncodingChanges();
            var hasNewerChanges = document.ContentRevision != savedRevision;
            if (hasNewerChanges)
                document.IsModified = true;
            else
            {
                document.Editor.MarkSaved();
                document.RecoveryModified = false;
                document.IsModified = false;
            }
            document.NotifyIdentityChanged();
            await RefreshFileSyncBaselineAsync(document);
            hasNewerChanges = document.ContentRevision != savedRevision || document.IsModified;
            AddRecentFile(path!);
            UpdateStatus();
            StatusMessage.Text = hasNewerChanges
                ? $"{document.DisplayName} 파일을 저장했습니다. 저장 중 입력한 변경 내용은 아직 저장되지 않았습니다."
                : $"{document.DisplayName} 파일을 저장했습니다.";
            if (!hasNewerChanges) await DiscardRecoveryAsync(document);
            return !hasNewerChanges && document.ContentRevision == savedRevision && !document.IsModified;
        }
        finally
        {
            _savingDocuments.Remove(document);
        }
    }

    private static DocumentState ToCoreDocument(DocumentViewModel document) => new()
    {
        FilePath = document.FilePath,
        Text = document.Text,
        IsModified = document.IsModified,
        Encoding = document.Encoding,
        HasByteOrderMark = document.HasByteOrderMark,
        NewLine = document.NewLine
    };

    private async void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DocumentViewModel document) await CloseDocumentAsync(document);
        e.Handled = true;
    }

    private async void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentDocument is not null) await CloseDocumentAsync(CurrentDocument);
    }

    private async void CloseAllTabs_Click(object sender, RoutedEventArgs e) => await CloseAllDocumentsAsync();

    private async Task<bool> CloseDocumentAsync(DocumentViewModel document)
    {
        if (_windowClosed || _closingInProgress || _documentTransferRunning || _savingDocuments.Contains(document) || _encodingReloads.Contains(document)) return false;
        if (_closingAllDocuments || !_closingDocuments.Add(document)) return false;
        try
        {
            if (document.IsModified)
            {
                var answer = MessageBox.Show(this, $"'{document.DisplayName}'의 변경 내용을 저장할까요?", "문서 닫기", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) return false;
                if (answer == MessageBoxResult.Yes && !await SaveDocumentCoreAsync(document, false, allowClosing: true)) return false;
            }
            if (!Documents.Contains(document)) return false;
            if (!await DiscardRecoveryAsync(document)) return false;
            RemoveDocument(document);
            return true;
        }
        finally
        {
            _closingDocuments.Remove(document);
        }
    }

    private void RemoveDocument(DocumentViewModel document)
    {
        CancelRecoveryCapture(document);
        DisconnectEditor(document.Editor);
        var wasCurrent = document == CurrentDocument;
        Documents.Remove(document);
        _fileSyncStates.Remove(document);
        _externalFileOrder.Remove(document);
        ExternalChangeConfirmation.ForgetDocument(document.Id);
        if (ActiveDocumentTabs.Items.Count == 0)
            _activeDocumentTabs = LeftDocuments.Count > 0 ? DocumentTabs : RightDocuments.Count > 0 ? RightDocumentTabs : DocumentTabs;
        RefreshDiffSourceStates();
        NormalizeDocumentPanes();
        document.Editor.ReleaseResources();
        RefreshSearchSessionState();
        EmptyDocumentState.Visibility = Documents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
        if (wasCurrent) FocusCurrentDocumentAfterLayout();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentEditor?.CanUndo == true) CurrentEditor.Undo();
        UpdateStatus();
    }
    private void Redo_Click(object sender, RoutedEventArgs e) { if (CurrentEditor?.CanRedo == true) CurrentEditor.Redo(); }
    private void SelectAll_Click(object sender, RoutedEventArgs e) => CurrentEditor?.SelectAll();
    private void Find_Click(object sender, RoutedEventArgs e) => ShowSearchInput();
    private void Replace_Click(object sender, RoutedEventArgs e) => ShowReplaceInput();
    private void FindNext_Click(object sender, RoutedEventArgs e) { if (UseConditionSearchCheck.IsChecked == true) MoveToSearchResult(1); else FindOccurrence(false); }
    private void FindPrevious_Click(object sender, RoutedEventArgs e) { if (UseConditionSearchCheck.IsChecked == true) MoveToSearchResult(-1); else FindOccurrence(true); }
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        if (_checkingShutdown) { e.Cancel = true; return; }
        _checkingShutdown = true;
        try
        {
            if (_closingInProgress) { e.Cancel = true; return; }
            if (_documentTransferRunning || _closingAllDocuments || _closingDocuments.Count > 0 || _savingDocuments.Count > 0 || _encodingReloads.Count > 0 || _pendingFileOpens > 0)
            {
                e.Cancel = true;
                StatusMessage.Text = "진행 중인 파일 열기·저장·닫기가 끝난 뒤 다시 시도하세요.";
                return;
            }
            if (Application.Current is App app && !app.PrepareFileOpenForClose(this))
            {
                e.Cancel = true;
                StatusMessage.Text = "접수한 파일을 여는 중입니다. 완료 후 다시 닫아 주세요.";
                return;
            }
            if (_macroWindow is not null && !_macroWindow.PrepareClose())
            {
                e.Cancel = true;
                return;
            }
            e.Cancel = true;
            if (_closingInProgress) return;
            _closingInProgress = true;
            var activeDocument = CurrentDocument;
            // Closing cannot Hide or Close the same window until this event returns.
            await Dispatcher.Yield(DispatcherPriority.Normal);
            if (!await ConfirmCloseAllAsync())
            {
                _macroWindow?.CancelPreparedClose();
                _closingInProgress = false;
                return;
            }

            var approvedVersions = CaptureCloseVersions(Documents);
            foreach (var document in Documents.ToArray())
            {
                if (await DiscardRecoveryAsync(document)) continue;
                _macroWindow?.CancelPreparedClose();
                _closingInProgress = false;
                return;
            }
            if (Documents.Count != approvedVersions.Count || !CloseVersionsMatch(approvedVersions))
            {
                _macroWindow?.CancelPreparedClose();
                _closingInProgress = false;
                StatusMessage.Text = "종료 확인 후 문서가 변경되어 종료를 중단했습니다.";
                return;
            }
            if (Application.Current is App appBeforeClose &&
                !appBeforeClose.Windows.OfType<MainWindow>().Any(window => window != this && window.CanRetainExternalFiles))
                _settings.DocumentTabs = CaptureDocumentTabSession(activeDocument);
            CompleteShutdown();
            _allowClose = true;
            Close();
        }
        finally
        {
            _checkingShutdown = false;
            if (!_allowClose && Application.Current is App app) app.ResumeFileOpenRequests();
        }
    }

    private void CompleteShutdown()
    {
        ++_documentFocusGeneration;
        ++_resultFocusGeneration;
        _folderSearchCancellation?.Cancel();
        CloseToolsWindowForShutdown();
        StopFileSync();
        _settingsSaveTimer.Stop();
        Hide();
        _helpWindow?.Hide();
        _macroWindow?.Hide();
        _macroWindow?.Close();
        _helpWindow?.Close();
        if (!SaveSettings(false))
        {
            Show();
            MessageBox.Show(this, StatusMessage.Text, "설정 저장", MessageBoxButton.OK, MessageBoxImage.Warning);
            Hide();
        }
        DetachDiffWorkspace();
        foreach (var document in Documents)
        {
            CancelRecoveryCapture(document);
            DisconnectEditor(document.Editor);
            document.Editor.ReleaseResources();
        }
        _resultsWindow?.Close();
        SearchSessions.Clear();
        _searchSnapshots.Clear();
    }

    private async Task<bool> ConfirmCloseAllAsync(bool closingTabs = false)
    {
        var approvedVersions = CaptureCloseVersions(Documents);
        var modified = Documents.Where(item => item.IsModified).ToArray();
        for (var index = 0; index < modified.Length; index++)
        {
            var document = modified[index];
            SelectDocument(document);
            MessageBoxResult answer;
            if (closingTabs)
            {
                var dialog = new CloseTabsPrompt(document.DisplayName, modified.Length - index) { Owner = this };
                dialog.ShowDialog();
                if (dialog.DiscardRemaining) break;
                answer = dialog.Answer;
            }
            else
            {
                answer = MessageBox.Show(this, $"'{document.DisplayName}'의 변경 내용을 저장할까요?", "프로그램 종료", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            }
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.Yes && !await SaveDocumentCoreAsync(document, false, allowClosing: true)) return false;
            approvedVersions[document] = CloseVersion(document);
        }
        return Documents.Count == approvedVersions.Count && CloseVersionsMatch(approvedVersions);
    }

    private static (long Revision, int CodePage, bool Bom) CloseVersion(DocumentViewModel document) =>
        (document.ContentRevision, document.Encoding.CodePage, document.HasByteOrderMark);

    private static Dictionary<DocumentViewModel, (long Revision, int CodePage, bool Bom)> CaptureCloseVersions(IEnumerable<DocumentViewModel> documents) =>
        documents.ToDictionary(document => document, CloseVersion);

    private bool CloseVersionsMatch(Dictionary<DocumentViewModel, (long Revision, int CodePage, bool Bom)> versions) =>
        versions.All(entry => Documents.Contains(entry.Key) && CloseVersion(entry.Key) == entry.Value);

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (TryHandleResultsShortcut(e)) return;
        if (!TryMapShortcut(e.Key, Keyboard.Modifiers, out var shortcut)) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase &&
            shortcut is EditorShortcut.ZoomIn or EditorShortcut.ZoomOut or EditorShortcut.ZoomReset or EditorShortcut.GoToLine) return;
        e.Handled = true;
        ExecuteShortcut(shortcut);
    }

    private static bool TryMapShortcut(Key key, ModifierKeys modifiers, out EditorShortcut shortcut)
    {
        shortcut = default;
        if (modifiers == ModifierKeys.Control)
        {
            shortcut = key switch
            {
                Key.N => EditorShortcut.NewDocument,
                Key.O => EditorShortcut.OpenDocument,
                Key.S => EditorShortcut.SaveDocument,
                Key.W or Key.F4 => EditorShortcut.CloseDocument,
                Key.F => EditorShortcut.Find,
                Key.H => EditorShortcut.Replace,
                Key.G => EditorShortcut.GoToLine,
                Key.Add or Key.OemPlus => EditorShortcut.ZoomIn,
                Key.Subtract or Key.OemMinus => EditorShortcut.ZoomOut,
                Key.D0 or Key.NumPad0 => EditorShortcut.ZoomReset,
                Key.Tab or Key.PageDown => EditorShortcut.NextDocument,
                Key.PageUp => EditorShortcut.PreviousDocument,
                _ => default
            };
            return key is Key.N or Key.O or Key.S or Key.W or Key.F4 or Key.F or Key.H or Key.G or Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0 or Key.NumPad0 or Key.Tab or Key.PageDown or Key.PageUp;
        }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            shortcut = key switch
            {
                Key.S => EditorShortcut.SaveDocumentAs,
                Key.W => EditorShortcut.CloseAllDocuments,
                Key.Tab => EditorShortcut.PreviousDocument,
                Key.OemPlus => EditorShortcut.ZoomIn,
                _ => default
            };
            return key is Key.S or Key.W or Key.Tab or Key.OemPlus;
        }
        if (modifiers == ModifierKeys.None && key == Key.F3) { shortcut = EditorShortcut.FindNext; return true; }
        if (modifiers == ModifierKeys.Shift && key == Key.F3) { shortcut = EditorShortcut.FindPrevious; return true; }
        if (modifiers == ModifierKeys.None && key == Key.F1) { shortcut = EditorShortcut.Help; return true; }
        return false;
    }

    private void Editor_ShortcutRequested(object? sender, EditorShortcutEventArgs e)
    {
        if (e.Shortcut is EditorShortcut.PreviousDifference or EditorShortcut.NextDifference or
            EditorShortcut.MergeRightToLeft or EditorShortcut.MergeLeftToRight) return;
        e.Handled = true;
        var requestedDocument = sender is ScintillaEditorHost editor ? FindDocument(editor) : null;
        var generation = _documentFocusGeneration;
        Dispatcher.BeginInvoke(() =>
        {
            if (_windowClosed || _closingInProgress || _documentTransferRunning ||
                generation != _documentFocusGeneration || requestedDocument is null ||
                !Documents.Contains(requestedDocument) || requestedDocument != CurrentDocument) return;
            ExecuteShortcut(e.Shortcut);
        });
    }

    private void ExecuteShortcut(EditorShortcut shortcut)
    {
        switch (shortcut)
        {
            case EditorShortcut.NewDocument: NewDocument(); break;
            case EditorShortcut.OpenDocument: Open_Click(this, new RoutedEventArgs()); break;
            case EditorShortcut.SaveDocument: Save_Click(this, new RoutedEventArgs()); break;
            case EditorShortcut.SaveDocumentAs: SaveAs_Click(this, new RoutedEventArgs()); break;
            case EditorShortcut.CloseDocument: CloseTab_Click(this, new RoutedEventArgs()); break;
            case EditorShortcut.CloseAllDocuments: _ = CloseAllDocumentsAsync(); break;
            case EditorShortcut.Find: ShowSearchInput(); break;
            case EditorShortcut.Replace: ShowReplaceInput(); break;
            case EditorShortcut.GoToLine: CurrentEditor?.ShowGoToLineDialog(); break;
            case EditorShortcut.ZoomIn: ApplyEditorFontSize(_settings.EditorFontSize + 1, OverflowFontSizeCombo); break;
            case EditorShortcut.ZoomOut: ApplyEditorFontSize(_settings.EditorFontSize - 1, OverflowFontSizeCombo); break;
            case EditorShortcut.ZoomReset: ApplyEditorFontSize(15, OverflowFontSizeCombo); break;
            case EditorShortcut.NextDocument: SelectRelativeDocument(1); break;
            case EditorShortcut.PreviousDocument: SelectRelativeDocument(-1); break;
            case EditorShortcut.FindNext: if (UseConditionSearchCheck.IsChecked == true) MoveToSearchResult(1); else FindOccurrence(false); break;
            case EditorShortcut.FindPrevious: if (UseConditionSearchCheck.IsChecked == true) MoveToSearchResult(-1); else FindOccurrence(true); break;
            case EditorShortcut.Help: ShowHelpWindow(); break;
        }
    }

    private async Task CloseAllDocumentsAsync()
    {
        if (_windowClosed || _closingInProgress || _documentTransferRunning || _pendingFileOpens > 0 || _savingDocuments.Count > 0 || _encodingReloads.Count > 0 || _closingAllDocuments || _closingDocuments.Count > 0) return;
        _closingAllDocuments = true;
        try
        {
            if (!await ConfirmCloseAllAsync(closingTabs: true)) return;
            var approvedVersions = CaptureCloseVersions(Documents);
            foreach (var document in Documents.ToArray())
                if (!await DiscardRecoveryAsync(document)) return;
            if (Documents.Count != approvedVersions.Count || !CloseVersionsMatch(approvedVersions)) return;
            foreach (var document in approvedVersions.Keys) RemoveDocument(document);
        }
        finally
        {
            _closingAllDocuments = false;
        }
    }

    private void SelectRelativeDocument(int direction)
    {
        var tabs = ActiveDocumentTabs;
        if (tabs.Items.Count < 2) return;
        var index = tabs.SelectedIndex;
        tabs.SelectedIndex = (index + direction + tabs.Items.Count) % tabs.Items.Count;
        CurrentEditor?.FocusEditor();
    }

    private void ShowSearchInput()
    {
        if (UseConditionSearchCheck.IsChecked != true && CurrentEditor is { IsEditorFocused: true, HasSelection: true } editor &&
            !editor.SelectedText.Contains('\n') && !editor.SelectedText.Contains('\r'))
        {
            UseConditionSearchCheck.IsChecked = false;
            LiteralFindBox.Text = editor.SelectedText;
        }
        var input = UseConditionSearchCheck.IsChecked == true ? _settings.LastSearchField switch { "Any" => SimpleAnyBox, "Exclude" => SimpleExcludeBox, _ => SimpleAllBox } : LiteralFindBox;
        FocusToolInput(0, input, true);
    }

    private void ShowReplaceInput()
    {
        if (CurrentEditor is { IsEditorFocused: true, HasSelection: true } editor)
            ReplaceFromBox.Text = editor.SelectedText;
        FocusToolInput(1, ReplaceFromBox, true);
    }

    private void Editor_CaretChanged(object? sender, EventArgs e) => UpdateStatus();
    private void Editor_RevisionChanged(object? sender, EventArgs e)
    {
        if (sender is ScintillaEditorHost editor && FindDocument(editor) is { } document && document == _resultDocument && document.ContentRevision != _resultSourceRevision)
            InvalidateResults("원문이 변경되었습니다. 검색 또는 미리보기를 다시 실행하세요.");
        RefreshSearchSessionState();
        RefreshDiffSourceStates();
        UpdateStatus();
    }

    private void Editor_DirtyChanged(object? sender, EventArgs e)
    {
        if (sender is ScintillaEditorHost editor && FindDocument(editor) is { } document)
            document.IsModified = editor.IsModified;
    }

    private void DocumentTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != sender || sender != ActiveDocumentTabs) return;
        UpdateStatus();
        _ = PollFileChangesAsync();
    }

    private void UpdateStatus()
    {
        var document = CurrentDocument;
        var editor = CurrentEditor;
        var canUndo = editor?.CanUndo == true;
        UndoButton.IsEnabled = UndoMenuItem.IsEnabled = ToolsUndoButton.IsEnabled = PreviewUndoButton.IsEnabled = canUndo;
        _macroWindow?.RefreshDocumentState();
        RefreshToolsTarget();
        if (document is null)
        {
            if (UseCurrentDocumentFolderButton is not null) UseCurrentDocumentFolderButton.IsEnabled = false;
            CaretStatus.Text = "줄 -, 열 -"; LineCountStatus.Text = "0줄"; EncodingStatus.Text = "-"; NewLineStatus.Text = "-"; return;
        }
        if (UseCurrentDocumentFolderButton is not null)
            UseCurrentDocumentFolderButton.IsEnabled = document.FilePath is { Length: > 0 } path && Path.IsPathFullyQualified(path);
        CaretStatus.Text = $"줄 {(editor?.CurrentLine ?? 0) + 1}, 열 {(editor?.CurrentColumn ?? 0) + 1}";
        if (editor is { HasSelection: true })
            CaretStatus.Text += $"  ·  선택 {editor.SelectionRange.Length:N0}자";
        LineCountStatus.Text = $"{editor?.LineCount ?? 1:N0}줄";
        EncodingStatus.Text = DocumentEncodings.GetDisplayName(DocumentEncodings.FromEncoding(document.Encoding, document.HasByteOrderMark));
        if (document.HasDecodingReplacements) EncodingStatus.Text += " · 문자 대체";
        WordWrapMenuItem.IsChecked = editor?.WordWrap == true;
        NewLineStatus.Text = document.NewLine == "\r\n" ? "CRLF" : document.NewLine == "\n" ? "LF" : "CR";
    }

    private void ConfigureEditor(DocumentViewModel document)
    {
        var editor = document.Editor;
        editor.EnableSelectionOccurrences();
        editor.SetWordWrap(_settings.DefaultWordWrap);
        ConnectEditor(document);
        editor.HighlightColor = _settings.HighlightColor;
        ApplyEditorAppearance(editor);
    }

    private void ConnectEditor(DocumentViewModel document)
    {
        var editor = document.Editor;
        editor.EditorFocused += Editor_Focused;
        editor.CaretChanged += Editor_CaretChanged;
        editor.RevisionChanged += Editor_RevisionChanged;
        editor.DirtyChanged += Editor_DirtyChanged;
        editor.ShortcutRequested += Editor_ShortcutRequested;
        editor.HighlightColorChanged += SaveHighlightColor;
        editor.HighlightFailed += Editor_HighlightFailed;
        editor.FilesDropped += Editor_FilesDropped;
    }

    private void Editor_Focused(object? sender, EventArgs e)
    {
        if (sender is ScintillaEditorHost editor && FindDocument(editor) is { } document) SelectDocument(document);
    }

    private void Editor_HighlightFailed(string message) => StatusMessage.Text = message;
    private void Editor_FilesDropped(IReadOnlyList<string> paths) =>
        _ = Dispatcher.InvokeAsync(async () => await OpenFilesAsync(paths));

    private void DisconnectEditor(ScintillaEditorHost editor)
    {
        editor.EditorFocused -= Editor_Focused;
        editor.CaretChanged -= Editor_CaretChanged;
        editor.RevisionChanged -= Editor_RevisionChanged;
        editor.DirtyChanged -= Editor_DirtyChanged;
        editor.ShortcutRequested -= Editor_ShortcutRequested;
        editor.HighlightColorChanged -= SaveHighlightColor;
        editor.HighlightFailed -= Editor_HighlightFailed;
        editor.FilesDropped -= Editor_FilesDropped;
    }
    private DocumentViewModel? FindDocument(ScintillaEditorHost editor) => Documents.FirstOrDefault(document => document.Editor == editor);

    private void SimpleCondition_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderSimpleTags();
        UpdateConditionSummary();
    }
    private void SearchInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !SearchAllButton.IsEnabled) return;
        e.Handled = true;
        Search_Click(sender, new RoutedEventArgs());
    }

    private void UpdateConditionSummary()
    {
        var useConditions = UseConditionSearchCheck.IsChecked == true;
        var terms = useConditions ? SimpleDescriptions() : Array.Empty<string>();
        var hasLiteral = !string.IsNullOrEmpty(LiteralFindBox.Text);
        var canSearch = useConditions ? terms.Length > 0 : hasLiteral;
        ConditionSummaryText.Text = !canSearch ? string.Empty : useConditions
            ? $"{string.Join(", ", terms)}인 줄을 찾습니다."
            : $"'{LiteralFindBox.Text}'을(를) 찾습니다.";
        ConditionSummaryBorder.Visibility = string.IsNullOrEmpty(ConditionSummaryText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ConditionInputsPanel.Visibility = useConditions ? Visibility.Visible : Visibility.Collapsed;
        LiteralFindBox.IsEnabled = !useConditions;
        LiteralFindBox.ToolTip = useConditions ? "포함·제외 조건 사용 중입니다. 아래 조건으로 검색합니다."
            : System.Windows.Automation.AutomationProperties.GetHelpText(LiteralFindBox);
        FindKeyHint.Visibility = useConditions ? Visibility.Collapsed : Visibility.Visible;
        ClearLiteralFindButton.Visibility = !useConditions && hasLiteral ? Visibility.Visible : Visibility.Collapsed;
        SearchButton.IsEnabled = !useConditions && hasLiteral;
        var inFolder = FolderSearchCheck.IsChecked == true;
        SearchOpenButton.IsEnabled = canSearch && _folderSearchCancellation is null;
        SearchAllButton.IsEnabled = SearchOpenButton.IsEnabled && (!inFolder || !string.IsNullOrWhiteSpace(SearchFolderPathBox.Text));
        SearchAllButton.Content = inFolder ? "폴더 모두 찾기" : "모두 찾기";
        SearchAllButton.ToolTip = inFolder ? "선택한 폴더에서 결과를 모아 표시" : "현재 문서의 결과를 아래에 모아 표시";
    }

    private void ContextLines_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var count = SelectedNumber((ComboBox)sender);
        SearchResultOptionsExpander.Header = count > 0 ? $"결과 표시 · 앞뒤 {count}줄" : "결과 표시";
    }

    private string[] SimpleDescriptions()
    {
        var all = ParseTerms(SimpleAllBox.Text).Select(value => $"'{value}' 모두 포함");
        var any = ParseTerms(SimpleAnyBox.Text).Select(value => $"'{value}' 중 하나 포함");
        var excluded = ParseTerms(SimpleExcludeBox.Text).Select(value => $"'{value}' 제외");
        return all.Concat(any).Concat(excluded).ToArray();
    }

    private static string[] ParseTerms(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(value => value.Length > 0).ToArray();

    private void RenderSimpleTags()
    {
        if (SimpleAllTags is null || SimpleAnyTags is null || SimpleExcludeTags is null) return;
        RenderTagList(SimpleAllTags, SimpleAllBox);
        RenderTagList(SimpleAnyTags, SimpleAnyBox);
        RenderTagList(SimpleExcludeTags, SimpleExcludeBox);
    }

    private void RenderTagList(Panel host, TextBox source)
    {
        host.Children.Clear();
        foreach (var term in ParseTerms(source.Text))
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = term, VerticalAlignment = VerticalAlignment.Center });
            var remove = new Button { Content = "×", ToolTip = $"'{term}' 조건 삭제", MinWidth = 24, MinHeight = 24, Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(5, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"'{term}' 조건 삭제");
            remove.Click += (_, _) =>
            {
                var terms = ParseTerms(source.Text).ToList();
                var index = terms.FindIndex(value => string.Equals(value, term, StringComparison.Ordinal));
                if (index >= 0) terms.RemoveAt(index);
                source.Text = string.Join(", ", terms);
                source.CaretIndex = source.Text.Length;
                source.Focus();
            };
            content.Children.Add(remove);
            var chip = new Border { Child = content, CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 2, 3, 2), Margin = new Thickness(0, 0, 5, 4) };
            chip.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            chip.BorderThickness = new Thickness(1);
            host.Children.Add(chip);
        }
    }

    private ConditionNode BuildSimpleCondition()
    {
        var children = new List<ConditionNode>();
        children.AddRange(ParseTerms(SimpleAllBox.Text).Select(value => new TextCondition(TextConditionKind.Contains, value)));
        var any = ParseTerms(SimpleAnyBox.Text).Select(value => (ConditionNode)new TextCondition(TextConditionKind.Contains, value)).ToArray();
        if (any.Length > 0) children.Add(new ConditionGroup(ConditionOperator.Any, any));
        children.AddRange(ParseTerms(SimpleExcludeBox.Text).Select(value => new TextCondition(TextConditionKind.DoesNotContain, value)));
        return new ConditionGroup(ConditionOperator.All, children);
    }

    private SavedSearch CaptureSearch(SearchOptions options)
    {
        // A background search can finish after the user has already typed the next query.
        var state = SearchInputState.CreateSimple(
            ParseTerms(SimpleAllBox.Text), ParseTerms(SimpleAnyBox.Text), ParseTerms(SimpleExcludeBox.Text),
            new SavedSearchOptions { MatchCase = options.MatchCase, WholeWord = options.WholeWord, ContextLines = options.ContextLines });
        state.LiteralText = LiteralFindBox.Text;
        state.UseConditions = UseConditionSearchCheck.IsChecked == true;
        return new SavedSearch { Search = state, Summary = ActiveSearchSummary(), ExecutedAt = DateTimeOffset.Now };
    }

    private void RestoreSearchState(SearchInputState state)
    {
        LiteralFindBox.Text = state.LiteralText;
        UseConditionSearchCheck.IsChecked = state.UseConditions;
        SimpleAllBox.Text = string.Join(", ", state.SimpleAllTerms);
        SimpleAnyBox.Text = string.Join(", ", state.SimpleAnyTerms);
        SimpleExcludeBox.Text = string.Join(", ", state.SimpleExcludeTerms);
        MatchCaseCheck.IsChecked = state.Options.MatchCase;
        WholeWordCheck.IsChecked = state.Options.WholeWord;
        SelectComboItem(ContextLinesCombo, state.Options.ContextLines.ToString());
        RenderSimpleTags(); UpdateConditionSummary();
    }

    private void RecordRecentSearch(SavedSearch search)
    {
        SavedSearchHistory.AddOrMoveToFront(_settings.RecentSearches, search);
        MarkSettingsDirty();
    }

    private void RecentSearches_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_settings.RecentSearches.Count == 0) menu.Items.Add(new MenuItem { Header = "최근 검색 없음", IsEnabled = false });
        foreach (var saved in _settings.RecentSearches.ToArray())
        {
            var header = saved.Summary.Length > 60 ? saved.Summary[..60] + "…" : saved.Summary;
            var parent = new MenuItem { Header = header, ToolTip = $"{saved.Summary}\n{saved.ExecutedAt.ToLocalTime():yyyy-MM-dd HH:mm}" };
            var load = new MenuItem { Header = "조건 불러오기" };
            load.Click += (_, _) => RestoreSearchState(saved.Search);
            var remove = new MenuItem { Header = "기록 삭제" };
            remove.Click += (_, _) => { _settings.RecentSearches.Remove(saved); MarkSettingsDirty(); };
            parent.Items.Add(load); parent.Items.Add(remove); menu.Items.Add(parent);
        }
        if (_settings.RecentSearches.Count > 0)
        {
            menu.Items.Add(new Separator());
            var clear = new MenuItem { Header = "모든 최근 검색 삭제" };
            clear.Click += (_, _) => { _settings.RecentSearches.Clear(); MarkSettingsDirty(); };
            menu.Items.Add(clear);
        }
        menu.PlacementTarget = (Button)sender; menu.IsOpen = true;
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (FolderSearchCheck.IsChecked == true) { SearchFolder_Click(sender, e); return; }
        if (_windowClosed || _closingInProgress || CurrentDocument is null || _folderSearchCancellation is not null) return;
        var owner = SearchDialogOwner(sender);
        using var cancellation = new CancellationTokenSource();
        _folderSearchCancellation = cancellation;
        CancelFolderSearchButton.Visibility = Visibility.Visible;
        try
        {
            var condition = ActiveSearchCondition();
            var options = CurrentSearchOptions();
            var search = CaptureSearch(options);
            var document = CurrentDocument;
            var revision = document.ContentRevision;
            var key = (document, revision);
            if (!_searchSnapshots.TryGetValue(key, out var snapshot))
            {
                snapshot = new SearchSnapshot(document, revision, document.Text, document.NewLine);
                _searchSnapshots.Add(key, snapshot);
            }
            UpdateConditionSummary();
            var results = snapshot.Text.Length < 1_000_000
                ? _searchEngine.SearchRanges(snapshot.Text, condition, options, cancellation.Token)
                : await Task.Run(() => _searchEngine.SearchRanges(snapshot.Text, condition, options, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closingInProgress) return;
            (HashSet<int> Matched, KeyValuePair<int, TextRange>[] Display) PrepareRows()
            {
                var matched = new HashSet<int>();
                var display = new Dictionary<int, TextRange>();
                foreach (var result in results)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    matched.Add(result.LineNumber);
                    foreach (var context in result.Context)
                        display.TryAdd(context.LineNumber, context.Range);
                }
                var ordered = display.OrderBy(item => item.Key).ToArray();
                cancellation.Token.ThrowIfCancellationRequested();
                return (matched, ordered);
            }
            var preparedRows = snapshot.Text.Length < 1_000_000 ? PrepareRows() : await Task.Run(PrepareRows, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_windowClosed || _closingInProgress) return;
            var session = new SearchResultSession
            {
                Title = $"{ShortSearchSummary(search.Summary)} · {results.Count:N0}",
                ToolTip = $"{document.DisplayName}\n{search.Summary}\n{search.ExecutedAt:yyyy-MM-dd HH:mm:ss}",
                ConditionSummary = search.Summary,
                Snapshot = snapshot,
                MatchedLineNumbers = results.Select(result => result.LineNumber).ToArray()
            };
            var rowCount = 0;
            foreach (var line in preparedRows.Display)
            {
                session.Rows.Add(new SearchResultRow(line.Key, snapshot.Text.Substring(line.Value.Start, line.Value.Length), !preparedRows.Matched.Contains(line.Key)));
                if (++rowCount % 2048 == 0)
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (_closingInProgress) return;
                }
            }
            RecordRecentSearch(search);
            snapshot.ReferenceCount++;
            SearchSessions.Add(session);
            SearchResultTabs.SelectedItem = session;
            if (TransformPreviewView.Visibility != Visibility.Visible)
                ShowSearchResults();
            RefreshSearchSessionState();
            StatusMessage.Text = results.Count == 0 ? "일치하는 줄이 없습니다." : $"{results.Count:N0}개 줄을 찾았습니다.";
            if (results.Count == 0) ShowNoSearchResults(owner);
        }
        catch (OperationCanceledException) { StatusMessage.Text = "검색을 중단했습니다."; }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, exception.Message, "조건 검색", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            _folderSearchCancellation = null;
            CancelFolderSearchButton.Visibility = Visibility.Collapsed;
            foreach (var unused in _searchSnapshots.Where(item => item.Value.ReferenceCount == 0).Select(item => item.Key).ToArray())
                _searchSnapshots.Remove(unused);
            UpdateConditionSummary();
        }
    }

    private void MoveToSearchResult(int direction)
    {
        if (SearchResultTabs.SelectedItem is not SearchResultSession session || session.Rows.Count == 0 || _activeResultsList is null) return;
        var matches = session.Rows.Where(row => !row.IsContext).ToArray();
        if (matches.Length == 0) return;
        var current = _activeResultsList.SelectedItem as SearchResultRow;
        var index = Array.IndexOf(matches, current);
        index = index < 0 ? (direction > 0 ? 0 : matches.Length - 1) : (index + direction + matches.Length) % matches.Length;
        var row = matches[index];
        _activeResultsList.SelectedItem = row;
        _activeResultsList.ScrollIntoView(row);
        if (row.Source is not null) { _ = NavigateExternalResultAsync(_activeResultsList, row); return; }
        if (IsSessionCurrent(session))
        {
            SelectDocument(session.Snapshot!.Source);
            session.Snapshot.Source.Editor.GoToLine(row.LineNumber);
        }
    }

    private void GoToLine(int lineNumber)
    {
        var editor = CurrentEditor;
        if (editor is null || lineNumber < 1 || lineNumber > editor.LineCount) return;
        editor.GoToLine(lineNumber);
    }

    private ListBox? _activeResultsList;
    private SearchResultSession? ActiveSearchSession => SearchResultTabs.SelectedItem as SearchResultSession;
    private bool IsSessionCurrent(SearchResultSession session) => session.Snapshot is { } snapshot && IsSnapshotCurrent(snapshot);
    private bool IsSnapshotCurrent(SearchSnapshot snapshot) => Documents.Contains(snapshot.Source) && snapshot.Source.ContentRevision == snapshot.Revision;
    private void SearchResultsList_Loaded(object sender, RoutedEventArgs e) { _activeResultsList = (ListBox)sender; RefreshSearchSessionState(); }
    private void SearchResultsList_Unloaded(object sender, RoutedEventArgs e)
    {
        // Moving the same panel to another window must retain its selection and copy target.
        if (ReferenceEquals(sender, _activeResultsList) && ((ListBox)sender).DataContext != ActiveSearchSession)
            _activeResultsList = null;
    }
    private void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _activeResultsList = (ListBox)sender;
        RefreshSearchSessionState();
    }
    private void SearchResultsList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var list = (ListBox)sender;
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem { DataContext: SearchResultRow row })
            NavigateResult(list, row);
    }
    private void SearchResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => NavigateSelectedResult((ListBox)sender);
    private void SearchResultsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { NavigateSelectedResult((ListBox)sender); e.Handled = true; }
        else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { CopyRows(((ListBox)sender).SelectedItems.Cast<SearchResultRow>()); e.Handled = true; }
    }
    private void NavigateSelectedResult(ListBox list)
    {
        if (list.SelectedItem is SearchResultRow row) NavigateResult(list, row);
    }
    private void NavigateResult(ListBox list, SearchResultRow row)
    {
        if (ActiveSearchSession is not { } session) return;
        if (row.Source is not null) { _ = NavigateExternalResultAsync(list, row); return; }
        if (!IsSessionCurrent(session))
        {
            StatusMessage.Text = "원문이 변경되거나 닫혀 이동할 수 없습니다. 복사와 새 문서 추출은 가능합니다.";
            return;
        }
        SelectDocument(session.Snapshot!.Source);
        session.Snapshot.Source.Editor.GoToLine(row.LineNumber, focusEditor: false);
        list.Focus();
    }
    private void SearchResultTabs_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (e.Source == SearchResultTabs) RefreshSearchSessionState(); }
    private void IncludeLineNumbers_Changed(object sender, RoutedEventArgs e) { if (ActiveSearchSession is { } session) session.IncludeLineNumbers = IncludeLineNumbersCheck.IsChecked == true; }
    private void RefreshSearchSessionState()
    {
        var session = ActiveSearchSession;
        var hasMatches = session?.Rows.Any(row => !row.IsContext) == true;
        var selected = _activeResultsList is { } list && list.DataContext == session ? list.SelectedItems : null;
        CopyAllResultsButton.IsEnabled = ExtractAllButton.IsEnabled = hasMatches;
        CopySelectedResultsButton.IsEnabled = selected?.Count > 0;
        ExtractSelectedButton.IsEnabled = selected?.Cast<SearchResultRow>().Any(row => !row.IsContext) == true;
        DeleteSelectedButton.IsEnabled = DeleteAllButton.IsEnabled = false;
        if (session is null) { SearchSessionStatus.Text = "검색 결과 없음"; return; }
        IncludeLineNumbersCheck.IsChecked = session.IncludeLineNumbers;
        var current = IsSessionCurrent(session);
        SearchSessionStatus.Text = session.Snapshot is null ? session.Description ?? "여러 파일 검색 · 클릭하면 해당 파일로 이동 · 원문 삭제는 문서별 검색에서 사용" : current ? $"{session.Snapshot.Source.DisplayName} · 클릭하면 원문으로 이동" : $"{session.Snapshot.Source.DisplayName} · 원문 변경 또는 닫힘 (복사·새 문서 가능, 이동·삭제 불가)";
        DeleteSelectedButton.IsEnabled = current && ExtractSelectedButton.IsEnabled;
        DeleteAllButton.IsEnabled = current && hasMatches;
    }
    private IEnumerable<SearchResultRow> SelectedMatchRows() => _activeResultsList?.SelectedItems.Cast<SearchResultRow>().Where(row => !row.IsContext) ?? [];
    private void CopySelectedResults_Click(object sender, RoutedEventArgs e) => CopyRows(_activeResultsList?.SelectedItems.Cast<SearchResultRow>() ?? []);
    private void CopyAllResults_Click(object sender, RoutedEventArgs e) => CopyRows(ActiveSearchSession?.Rows.Where(row => !row.IsContext) ?? []);
    private void CopyRows(IEnumerable<SearchResultRow> source)
    {
        if (ActiveSearchSession is not { } session) return;
        var selected = source.ToHashSet();
        var rows = session.Rows.Where(selected.Contains).ToArray(); if (rows.Length == 0) return;
        Clipboard.SetText(string.Join(session.NewLine, rows.Select(row => session.IncludeLineNumbers ? $"{row.SourceLabel}{(row.Source is null ? "" : ":")}{row.LineNumber}: {row.Text}" : row.Text)));
        StatusMessage.Text = $"{rows.Length:N0}개 결과를 복사했습니다.";
    }
    private void ExtractSelectedResults_Click(object sender, RoutedEventArgs e) => ExtractResultRows(SelectedMatchRows());
    private void ExtractAllResults_Click(object sender, RoutedEventArgs e) => ExtractResultRows(ActiveSearchSession?.Rows.Where(row => !row.IsContext) ?? []);
    private void ExtractResultRows(IEnumerable<SearchResultRow> rows)
    {
        if (ActiveSearchSession is not { } session) return;
        if (session.Snapshot is not null) { ExtractSessionRows(rows.Select(row => row.LineNumber)); return; }
        var selected = rows.ToHashSet();
        var text = string.Join(session.NewLine, session.Rows.Where(row => !row.IsContext && selected.Contains(row)).Select(row => row.Text));
        if (selected.Count > 0) NewDocument(text);
    }
    private void ExtractSessionRows(IEnumerable<int> lines)
    {
        if (ActiveSearchSession is not { Snapshot: { } } session) return;
        var numbers = lines.Distinct().Order().ToArray(); if (numbers.Length == 0) return;
        var result = _transformService.ExtractLines(session.Snapshot.Text, numbers, 0, session.Snapshot.NewLine);
        NewDocument(result.Text);
        if (CurrentDocument is { } document)
        {
            document.NewLine = session.Snapshot.NewLine;
            document.Editor.SetNewLine(document.NewLine);
            UpdateStatus();
        }
        StatusMessage.Text = $"{numbers.Length:N0}개 줄을 새 탭으로 추출했습니다.";
    }
    private void DeleteSelectedResults_Click(object sender, RoutedEventArgs e) => DeleteSessionRows(SelectedMatchRows().Select(row => row.LineNumber));
    private void DeleteAllResults_Click(object sender, RoutedEventArgs e) => DeleteSessionRows(ActiveSearchSession?.MatchedLineNumbers ?? []);
    private void DeleteSessionRows(IEnumerable<int> lines)
    {
        if (ActiveSearchSession is not { } session || !IsSessionCurrent(session)) return;
        var numbers = lines.Distinct().Order().ToArray(); if (numbers.Length == 0) return;
        SelectDocument(session.Snapshot!.Source);
        ShowTransformPreview(_transformService.DeleteLines(session.Snapshot.Source.Text, numbers, session.Snapshot.Source.NewLine), "일치 줄 삭제");
    }
    private void SearchResultClose_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is SearchResultSession session) CloseSearchSession(session); e.Handled = true; }
    private void CloseOtherResults_Click(object sender, RoutedEventArgs e) { if (ActiveSearchSession is not { } keep) return; foreach (var session in SearchSessions.Where(x => x != keep).ToArray()) CloseSearchSession(session); }
    private void CloseAllResults_Click(object sender, RoutedEventArgs e) { foreach (var session in SearchSessions.ToArray()) CloseSearchSession(session); HideResultPanelIfEmpty(); }
    private void TrimOperationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EndMarkerPanel is null) return;
        UpdateTransformDescription();
        var index = TrimOperationCombo.SelectedIndex;
        var markerOperation = index is >= 0 and <= 3;
        var between = index is 2 or 3;
        MarkerInputsPanel.Visibility = markerOperation ? Visibility.Visible : Visibility.Collapsed;
        EndMarkerPanel.Visibility = between ? Visibility.Visible : Visibility.Collapsed;
        TrimOptionsPanel.Visibility = markerOperation ? Visibility.Visible : Visibility.Collapsed;
        KeepEndCheck.Visibility = between ? Visibility.Visible : Visibility.Collapsed;
        CharacterCountPanel.Visibility = index is 4 or 5 ? Visibility.Visible : Visibility.Collapsed;
        ValueInputPanel.Visibility = index is 6 or 7 or 8 or 9 ? Visibility.Visible : Visibility.Collapsed;
        LineNumberPanel.Visibility = index is 10 or 11 ? Visibility.Visible : Visibility.Collapsed;
        StartNumberPanel.Visibility = index == 10 ? Visibility.Visible : Visibility.Collapsed;
        IncludeBlankLinesCheck.Visibility = index is 6 or 7 or 10 ? Visibility.Visible : Visibility.Collapsed;
        ValueInputLabel.Text = index switch { 6 => "앞에 추가할 텍스트", 7 => "뒤에 추가할 텍스트", 8 => "나눌 구분자", 9 => "줄을 이을 구분자", _ => "텍스트" };
    }

    private void PreviewTrim_Click(object sender, RoutedEventArgs e) => RunSelectedTransform(preview: true);
    private void ApplyTrimDirect_Click(object sender, RoutedEventArgs e) => RunSelectedTransform(preview: false);

    private void RunSelectedTransform(bool preview)
    {
        if (CurrentDocument is null) return;
        var index = TrimOperationCombo.SelectedIndex;
        var newLine = CurrentDocument.NewLine;
        var value = ValueInputBox.Text;
        var includeBlank = IncludeBlankLinesCheck.IsChecked == true;
        var separator = LineNumberSeparatorBox.Text;
        Func<string, TextTransformResult> transform;
        if (index is >= 0 and <= 3)
        {
            if (string.IsNullOrEmpty(StartMarkerBox.Text)) { ShowInputMessage("시작 기준 텍스트를 입력하세요.", StartMarkerBox); return; }
            if (index is 2 or 3 && string.IsNullOrEmpty(EndMarkerBox.Text)) { ShowInputMessage("종료 기준 텍스트를 입력하세요.", EndMarkerBox); return; }
            var operation = index switch { 1 => TrimOperation.RemoveAfter, 2 => TrimOperation.RemoveBetween, 3 => TrimOperation.KeepBetween, _ => TrimOperation.RemoveBefore };
            var options = new TrimOptions(operation, StartMarkerBox.Text, EndMarkerBox.Text, KeepStartCheck.IsChecked == true, KeepEndCheck.IsChecked == true, TrimMatchCaseCheck.IsChecked == true);
            transform = text => _transformService.Trim(text, options, newLine);
        }
        else if (index is 4 or 5)
        {
            if (!int.TryParse(CharacterCountBox.Text, out var count) || count < 0) { ShowInputMessage("삭제할 글자 수에 0 이상의 정수를 입력하세요.", CharacterCountBox); return; }
            transform = text => _transformService.RemoveCharacters(text, count, index == 4 ? CharacterRemovalSide.Left : CharacterRemovalSide.Right, newLine);
        }
        else if (index is >= 6 and <= 9)
        {
            if (index == 8 && string.IsNullOrEmpty(ValueInputBox.Text)) { ShowInputMessage("나눌 구분자를 입력하세요.", ValueInputBox); return; }
            transform = text => index switch
            {
                6 => _transformService.AddPrefix(text, value, includeBlank, newLine),
                7 => _transformService.AddSuffix(text, value, includeBlank, newLine),
                8 => _transformService.SplitByDelimiter(text, value, newLine),
                _ => _transformService.JoinLines(text, value)
            };
        }
        else
        {
            if (index == 10 && (!int.TryParse(StartNumberBox.Text, out var startNumber) || startNumber < 0)) { ShowInputMessage("시작 번호에 0 이상의 정수를 입력하세요.", StartNumberBox); return; }
            if (string.IsNullOrEmpty(LineNumberSeparatorBox.Text)) { ShowInputMessage("번호 구분자를 입력하세요.", LineNumberSeparatorBox); return; }
            var number = index == 10 ? int.Parse(StartNumberBox.Text) : 0;
            transform = text => index == 10
                ? _transformService.AddLineNumbers(text, number, separator, includeBlank, newLine)
                : _transformService.RemoveLineNumbers(text, separator, newLine);
        }
        var title = (TrimOperationCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "텍스트 정리";
        _ = RunTransformAsync(transform, title, preview);
    }

    private void ShowInputMessage(string message, FrameworkElement? input = null)
    {
        StatusMessage.Text = message;
        input?.Focus();
    }

    private void QuickTransform_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentDocument is null || sender is not FrameworkElement { Tag: string operation }) return;
        RunQuickTransform(operation, QuickTransformTitle(operation), preview: true);
    }

    private void ApplyQuickTransform_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentDocument is null || sender is not FrameworkElement { Tag: string operation }) return;
        RunQuickTransform(operation, QuickTransformTitle(operation), preview: false);
    }

    private void RunQuickTransform(string operation, string title, bool preview = true)
    {
        if (CurrentDocument is null) return;
        var trimBoth = QuickWhitespaceMode.SelectedIndex == 1;
        var newLine = CurrentDocument.NewLine;
        _ = RunTransformAsync(text => operation switch
        {
            "Duplicate" => _transformService.RemoveDuplicateLines(text, false, newLine),
            "Blank" => _transformService.RemoveBlankLines(text, newLine),
            "Collapse" => _transformService.CollapseBlankLines(text, newLine),
            "Whitespace" => trimBoth ? _transformService.TrimWhitespace(text, newLine) : _transformService.TrimTrailingWhitespace(text, newLine),
            _ => throw new ArgumentException("지원하지 않는 빠른 정리 기능입니다.", nameof(operation))
        }, title, preview);
    }

    private void RenderFavoriteTools()
    {
        if (FavoriteToolsPanel is null) return;
        FavoriteToolsPanel.Children.Clear();
        foreach (var id in _settings.FavoriteToolIds)
        {
            var tool = TextTools.FirstOrDefault(item => item.Id == id);
            if (tool is null) continue;
            var button = new Button { Content = tool.DisplayName, ToolTip = $"즐겨찾기: {tool.DisplayName}", Height = 26, Padding = new Thickness(8, 2, 8, 2), Tag = tool };
            button.Click += FavoriteTool_Click;
            FavoriteToolsPanel.Children.Add(button);
        }
        UpdateFavoriteOverflow();
    }

    private void FavoriteToolsEdit_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var tool in TextTools)
        {
            var item = new MenuItem { Header = tool.DisplayName, IsCheckable = true, IsChecked = _settings.FavoriteToolIds.Contains(tool.Id), Tag = tool };
            item.Click += (_, _) =>
            {
                if (item.IsChecked) { if (!_settings.FavoriteToolIds.Contains(tool.Id)) _settings.FavoriteToolIds.Add(tool.Id); }
                else _settings.FavoriteToolIds.Remove(tool.Id);
                RenderFavoriteTools(); MarkSettingsDirty();
            };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = FavoriteToolsEditButton; menu.IsOpen = true;
    }

    private void FavoriteTool_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ToolDescriptor tool) return;
        SetToolsVisible(true); ToolTabs.SelectedIndex = 1;
        if (tool.QuickOperation is not null) { RunQuickTransform(tool.QuickOperation, tool.DisplayName); return; }
        if (tool.OperationIndex is int index)
        {
            TrimOperationCombo.SelectedIndex = index;
            FocusToolInput(1, index switch { <= 3 => StartMarkerBox, <= 5 => CharacterCountBox, <= 9 => ValueInputBox, 10 => StartNumberBox, _ => LineNumberSeparatorBox }, false);
            return;
        }
        if (tool.Id == TextToolIds.RemoveLinesContaining) FocusToolInput(1, DeleteContainingBox, false);
        else if (tool.Id == TextToolIds.Replace) FocusToolInput(1, ReplaceFromBox, false);
    }

    private void PreviewDeleteContaining_Click(object sender, RoutedEventArgs e)
        => RunDeleteContaining(preview: true);

    private void ApplyDeleteContainingDirect_Click(object sender, RoutedEventArgs e)
        => RunDeleteContaining(preview: false);

    private void RunDeleteContaining(bool preview)
    {
        if (CurrentDocument is null) return;
        if (string.IsNullOrEmpty(DeleteContainingBox.Text)) { ShowInputMessage("삭제할 줄에 포함된 문장을 입력하세요.", DeleteContainingBox); return; }
        var value = DeleteContainingBox.Text;
        var matchCase = DeleteContainingMatchCaseCheck.IsChecked == true;
        var newLine = CurrentDocument.NewLine;
        _ = RunTransformAsync(text => _transformService.RemoveLinesContaining(text, value, matchCase, newLine),
            "특정 텍스트 포함 줄 삭제", preview);
    }

    private void PreviewReplace_Click(object sender, RoutedEventArgs e)
        => RunReplace(preview: true);

    private void ApplyReplaceDirect_Click(object sender, RoutedEventArgs e)
        => RunReplace(preview: false);

    private void RunReplace(bool preview)
    {
        if (CurrentDocument is null) return;
        if (string.IsNullOrEmpty(ReplaceFromBox.Text)) { ShowInputMessage("찾을 텍스트를 입력하세요.", ReplaceFromBox); return; }
        var from = ReplaceFromBox.Text;
        var to = ReplaceToBox.Text;
        var newLine = CurrentDocument.NewLine;
        _ = RunTransformAsync(text => _transformService.Replace(text, from, to, false, newLine), "일괄 치환", preview);
    }

    private bool ConfirmLongLineTransform(string text)
    {
        // Laying out one very long native line blocks input even if the transform ran in the background.
        if (text.Length < 10_000_000 || text.AsSpan().IndexOfAny('\r', '\n') >= 0) return true;
        var document = CurrentDocument;
        if (document is null) return false;
        var revision = document.ContentRevision;
        if (MessageBox.Show(this,
            $"결과가 한 줄에 약 {text.Length:N0}자입니다. 화면에 표시하는 동안 수 초에서 수십 초간 입력이 멈출 수 있습니다.\n\n현재 문서에 적용할까요?",
            "매우 긴 한 줄로 변경", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            StatusMessage.Text = "텍스트 정리를 취소했습니다. 원문은 그대로 유지됩니다.";
            return false;
        }
        // A modal dialog pumps the dispatcher, including file reloads and tab changes.
        if (!_closingInProgress && CurrentDocument == document && document.ContentRevision == revision) return true;
        StatusMessage.Text = "문서가 변경되어 정리 결과를 적용하지 않았습니다.";
        return false;
    }

    private void ApplyTransformDirect(TextTransformResult result, string title)
    {
        if (CurrentDocument is null || !ConfirmLongLineTransform(result.Text)) return;
        ClearTransformPreview();
        CurrentEditor?.ReplaceAll(result.Text);
        StatusMessage.Text = result.Summary.ChangedLines > 0
            ? $"{title}: {result.Summary.ChangedLines:N0}개 항목을 적용했습니다. Ctrl+Z로 되돌릴 수 있습니다."
            : $"{title}: 줄바꿈 형식을 맞췄습니다. Ctrl+Z로 되돌릴 수 있습니다.";
        UpdateStatus();
    }

    private void ShowTransformPreview(TextTransformResult result, string title)
    {
        _allPreviewRows = result.Preview;
        ApplyPreviewFilter();
        _pendingTransformedText = result.Text;
        CaptureResultSource();
        ResultHeader.Text = $"{title}  ·  변경 {result.Summary.ChangedLines:N0} / 건너뜀 {result.Summary.SkippedLines:N0} / 빈 줄 {result.Summary.EmptyResultLines:N0}";
        SearchResultsView.Visibility = Visibility.Collapsed;
        TransformPreviewView.Visibility = Visibility.Visible;
        ApplyTransformButton.Visibility = Visibility.Visible;
        ApplyTransformButton.IsEnabled = result.Summary.ChangedLines > 0 || result.Text != CurrentDocument?.Text;
        ExpandResults();
        StatusMessage.Text = "변경 전과 변경 후를 확인한 다음 적용하세요.";
    }

    private void ApplyTransform_Click(object sender, RoutedEventArgs e)
    {
        if (!TryValidateResultSource() || CurrentDocument is null || _pendingTransformedText is null) return;
        var pending = _pendingTransformedText;
        if (!ConfirmLongLineTransform(pending) || !ReferenceEquals(pending, _pendingTransformedText)) return;
        var editor = CurrentEditor;
        _resultDocument = null;
        if (editor is not null)
            editor.ReplaceAll(pending);
        _pendingTransformedText = null;
        ApplyTransformButton.Visibility = Visibility.Visible;
        ApplyTransformButton.IsEnabled = false;
        StatusMessage.Text = "텍스트 변경을 적용했습니다. Ctrl+Z로 되돌릴 수 있습니다.";
        UpdateStatus();
    }

    private void ShowSearchResults()
    {
        SearchResultsView.Visibility = Visibility.Visible;
        TransformPreviewView.Visibility = Visibility.Collapsed;
        ExpandResults();
    }

    private void PreviewFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PreviewRows is null) return;
        ApplyPreviewFilter();
    }

    private void ApplyPreviewFilter()
    {
        var filter = (PreviewFilterCombo?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "전체";
        PreviewRows = new TransformPreviewList(_allPreviewRows, filter switch { "변경" => TextChangeStatus.Changed, "건너뜀" => TextChangeStatus.Skipped, "유지" => TextChangeStatus.Unchanged, _ => (TextChangeStatus?)null });
        if (PreviewGrid is not null) PreviewGrid.ItemsSource = PreviewRows;
    }

    private void ClosePreview_Click(object sender, RoutedEventArgs e)
    {
        ClearTransformPreview();
        StatusMessage.Text = "변경 미리보기를 닫았습니다.";
    }

    private void ClearTransformPreview()
    {
        _allPreviewRows = [];
        ApplyPreviewFilter();
        _pendingTransformedText = null;
        _resultDocument = null;
        ApplyTransformButton.IsEnabled = false;
        _resultSourceRevision = 0;
        _resultInvalidated = false;
        TransformPreviewView.Visibility = Visibility.Collapsed;
        if (SearchSessions.Count > 0) ShowSearchResults(); else HideResultPanelIfEmpty();
    }

    private void HideResultPanelIfEmpty()
    {
        if (SearchSessions.Count > 0 || TransformPreviewView.Visibility == Visibility.Visible) return;
        if (_resultsWindow is { } window) { window.Close(); return; }
        _resultsMinimized = false;
        ResultRestoreBar.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed; ResultRow.MinHeight = 0; ResultRow.Height = new GridLength(0);
        ResultSplitterRow.Height = new GridLength(0); ResultsMenuItem.IsChecked = false;
    }

    private void CaptureResultSource()
    {
        _resultDocument = CurrentDocument;
        _resultSourceRevision = CurrentDocument?.ContentRevision ?? 0;
        _resultInvalidated = false;
    }

    private bool TryValidateResultSource()
    {
        var valid = !_resultInvalidated && CurrentDocument is not null && CurrentDocument == _resultDocument && CurrentDocument.ContentRevision == _resultSourceRevision;
        if (valid) return true;
        InvalidateResults("문서가 변경되어 이 결과를 적용할 수 없습니다. 검색 또는 미리보기를 다시 실행하세요.");
        MessageBox.Show(this, "결과를 만든 뒤 문서나 원문이 변경되었습니다.\n현재 문서에서 검색 또는 미리보기를 다시 실행해 주세요.", "결과가 만료됨", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void InvalidateResults(string message)
    {
        if (_resultDocument is null) return;
        _resultInvalidated = true;
        _pendingTransformedText = null;
        ApplyTransformButton.Visibility = Visibility.Visible;
        ApplyTransformButton.IsEnabled = false;
        ResultHeader.Text = "결과가 만료되었습니다  ·  다시 실행 필요";
        StatusMessage.Text = message;
    }

    private void ToggleTools_Click(object sender, RoutedEventArgs e)
    {
        SetToolsVisible((sender as MenuItem)?.IsChecked == true, true);
    }

    private void ToggleResults_Click(object sender, RoutedEventArgs e)
    {
        var show = (sender as MenuItem)?.IsChecked == true;
        if (show) ExpandResults();
        else MinimizeResults_Click(sender, e);
        MarkSettingsDirty();
    }

    private void PanelSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => MarkSettingsDirty();

    private void LightTheme_Click(object sender, RoutedEventArgs e) => ApplyTheme("Light");
    private void DarkTheme_Click(object sender, RoutedEventArgs e) => ApplyTheme("Dark");
    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        int index = ThemePalette.All.ToList().FindIndex(p => p.Id == _settings.Theme);
        ApplyTheme(ThemePalette.All[(index + 1) % ThemePalette.All.Count].Id);
    }

    private void ApplyTheme(string theme)
    {
        var palette = ThemePalette.Get(theme);
        _settings.Theme = palette.Id;
        var dictionaries = Resources.MergedDictionaries;
        if (dictionaries.Count == 0) dictionaries.Add(palette.CreateResources());
        else dictionaries[0] = palette.CreateResources();
        ThemeMenu.Items.Clear();
        foreach (var choice in ThemePalette.All)
        {
            var item = new MenuItem { Header = choice.Name, IsCheckable = true, IsChecked = choice.Id == palette.Id };
            item.Click += (_, _) => ApplyTheme(choice.Id);
            ThemeMenu.Items.Add(item);
        }
        foreach (var document in Documents) ApplyEditorAppearance(document.Editor);
        ApplyDiffAppearanceToWindows();
        MarkSettingsDirty();
    }

    private void FontSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFontSize || !IsLoaded || FontSizeCombo.SelectedItem is not ComboBoxItem item || !double.TryParse(item.Content?.ToString(), out var size)) return;
        ApplyEditorFontSize(size, OverflowFontSizeCombo);
    }

    private void OverflowFontSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFontSize || !IsLoaded || OverflowFontSizeCombo.SelectedItem is not ComboBoxItem item || !double.TryParse(item.Content?.ToString(), out var size)) return;
        ApplyEditorFontSize(size, FontSizeCombo);
    }

    private void ApplyEditorFontSize(double size, ComboBox counterpart)
    {
        size = Math.Clamp(Math.Round(size), 6, 72);
        _settings.EditorFontSize = size;
        Resources["EditorFontSize"] = size;
        SyncFontSizeInputs();
        foreach (var document in Documents) ApplyEditorAppearance(document.Editor);
        ApplyDiffAppearanceToWindows();
        MarkSettingsDirty();
    }

    private void FontFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyEditorFont((FontFamilyCombo.SelectedItem as FontChoice)?.FamilyName ?? FontFamilyCombo.SelectedItem?.ToString());
    }

    private void FontFamilyCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyEditorFont(FontFamilyCombo.Text);

    private void OverflowFontFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyEditorFont((OverflowFontFamilyCombo.SelectedItem as FontChoice)?.FamilyName ?? OverflowFontFamilyCombo.SelectedItem?.ToString());
    }

    private void OverflowFontFamilyCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyEditorFont(OverflowFontFamilyCombo.Text);

    private void ApplyEditorFont(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName)) return;
        var installed = FontFamilyCombo.Items.Cast<FontChoice>().FirstOrDefault(item =>
            string.Equals(item.FamilyName, familyName.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
            string.Equals(item.DisplayName, familyName.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
            familyName.Trim() == "맑은 고딕" && item.FamilyName == "Malgun Gothic");
        if (installed is null) return;
        _settings.EditorFontFamily = installed.FamilyName;
        FontFamilyCombo.SelectedItem = installed;
        OverflowFontFamilyCombo.SelectedItem = installed;
        Resources["EditorFontFamily"] = new FontFamily(installed.FamilyName);
        foreach (var document in Documents) ApplyEditorAppearance(document.Editor);
        ApplyDiffAppearanceToWindows();
        MarkSettingsDirty();
    }

    private void ApplyEditorAppearance(ScintillaEditorHost editor)
    {
        var dpiScale = IsLoaded ? (float)VisualTreeHelper.GetDpi(this).DpiScaleX : 1f;
        editor.ApplyAppearance(_settings.EditorFontFamily, (float)_settings.EditorFontSize, ThemePalette.Get(_settings.Theme), dpiScale);
    }

    private void Window_DpiChanged(object sender, DpiChangedEventArgs e)
    {
        foreach (var document in Documents) document.Editor.ApplyAppearance(_settings.EditorFontFamily, (float)_settings.EditorFontSize, ThemePalette.Get(_settings.Theme), (float)e.NewDpi.DpiScaleX);
        ApplyDiffAppearanceToWindows();
    }

    private void Window_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths) await OpenFilesAsync(paths);
    }

    private static FontChoice[]? _installedFonts;
    private void LoadInstalledFonts()
    {
        if (_installedFonts is null)
        {
            (string Display, string FamilyName, string[] Aliases)[] preferredAliases =
            {
                ("맑은 고딕 (Malgun Gothic)", "Malgun Gothic", ["Malgun Gothic", "맑은 고딕"]), ("D2Coding", "D2Coding", ["D2Coding"]),
                ("나눔고딕 (NanumGothic)", "NanumGothic", ["NanumGothic", "나눔고딕"]), ("Noto Sans KR", "Noto Sans KR", ["Noto Sans KR"]),
                ("Pretendard", "Pretendard", ["Pretendard"]), ("Cascadia Mono", "Cascadia Mono", ["Cascadia Mono"]), ("Consolas", "Consolas", ["Consolas"]),
                ("JetBrains Mono", "JetBrains Mono", ["JetBrains Mono"]), ("굴림 (Gulim)", "Gulim", ["Gulim", "굴림"]),
                ("돋움 (Dotum)", "Dotum", ["Dotum", "돋움"]), ("바탕 (Batang)", "Batang", ["Batang", "바탕"]),
                ("궁서 (Gungsuh)", "Gungsuh", ["Gungsuh", "궁서"]), ("Segoe UI", "Segoe UI", ["Segoe UI"])
            };
            var installed = Fonts.SystemFontFamilies.Select(family => family.Source).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var preferred = preferredAliases
                .Where(item => item.Aliases.Any(alias => installed.Contains(alias, StringComparer.CurrentCultureIgnoreCase)))
                .Select(item => new FontChoice(item.Display, item.FamilyName))
                .ToArray();
            var preferredInstalledNames = preferredAliases.SelectMany(item => item.Aliases).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var discoveredFonts = preferred
                .Concat(installed.Where(name => !preferredInstalledNames.Contains(name))
                    .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).Select(name => new FontChoice(name, name)))
                .ToArray();
            _installedFonts = discoveredFonts;
        }
        var orderedFonts = _installedFonts;
        FontFamilyCombo.ItemsSource = orderedFonts;
        OverflowFontFamilyCombo.ItemsSource = orderedFonts;
        var selected = orderedFonts.FirstOrDefault(item => string.Equals(item.FamilyName, _settings.EditorFontFamily, StringComparison.CurrentCultureIgnoreCase)
            || _settings.EditorFontFamily == "맑은 고딕" && item.FamilyName == "Malgun Gothic")
            ?? orderedFonts.FirstOrDefault(item => item.FamilyName == "Malgun Gothic")
            ?? orderedFonts.FirstOrDefault(item => item.FamilyName == "Consolas")
            ?? orderedFonts.FirstOrDefault()
            ?? new FontChoice("Consolas", "Consolas");
        _settings.EditorFontFamily = selected.FamilyName;
        Resources["EditorFontFamily"] = new FontFamily(selected.FamilyName);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateToolbarLayout));
        MarkSettingsDirty();
    }

    private void ToolbarOverflowButton_Click(object sender, RoutedEventArgs e) => ToolbarOverflowPopup.IsOpen = !ToolbarOverflowPopup.IsOpen;

    private void AddRecentFile(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        _settings.RecentFiles.RemoveAll(item => string.Equals(item, fullPath, StringComparison.OrdinalIgnoreCase));
        _settings.RecentFiles.Insert(0, fullPath);
        if (_settings.RecentFiles.Count > 10) _settings.RecentFiles.RemoveRange(10, _settings.RecentFiles.Count - 10);
        BuildRecentFilesMenu();
        MarkSettingsDirty();
    }

    private void BuildRecentFilesMenu()
    {
        RecentFilesMenu.Items.Clear();
        foreach (var path in _settings.RecentFiles.Where(File.Exists))
        {
            var item = new MenuItem { Header = Path.GetFileName(path), ToolTip = path, Tag = path };
            item.Click += async (_, _) => await OpenFileAsync(path);
            RecentFilesMenu.Items.Add(item);
        }
        if (RecentFilesMenu.Items.Count == 0) RecentFilesMenu.Items.Add(new MenuItem { Header = "최근 파일 없음", IsEnabled = false });
    }

    private void MarkSettingsDirty()
    {
        if (!_settingsReady || _closingInProgress) return;
        _settingsSaveTimer.Stop(); _settingsSaveTimer.Start();
    }

    private bool SaveSettings(bool showError = true)
    {
        if (!_settingsReady) return true;
        _settings.WindowWidth = RestoreBounds.Width;
        _settings.WindowHeight = RestoreBounds.Height;
        _settings.WindowLeft = RestoreBounds.Left;
        _settings.WindowTop = RestoreBounds.Top;
        _settings.WindowState = WindowState == WindowState.Maximized ? "Maximized" : "Normal";
        _settings.ToolPanelVisible = IsToolsVisible;
        _settings.ResultPanelVisible = !_resultsMinimized && ResultPanel.Visibility == Visibility.Visible;
        if (_toolsWindow is null && ToolColumn.Width.Value >= 280) _settings.ToolPanelWidth = ToolColumn.Width.Value;
        RememberResultHeight();
        var serialized = JsonSerializer.Serialize(_settings);
        if (serialized == _settingsSnapshot) return true;
        var result = SettingsService.TrySave(_settings);
        if (result.Succeeded) { _settingsSnapshot = serialized; return true; }
        StatusMessage.Text = $"설정을 저장하지 못했습니다: {result.Error?.Message}";
        if (showError) MessageBox.Show(this, StatusMessage.Text, "설정 저장", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void RestoreWindowPlacement()
    {
        var workArea = SystemParameters.WorkArea;
        if (_settings.WindowLeft is double left && _settings.WindowTop is double top &&
            double.IsFinite(left) && double.IsFinite(top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
            Top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
        }
        if (_settings.WindowState == "Maximized") WindowState = WindowState.Maximized;
    }

    private void RestorePanelVisibility()
    {
        ToolsMenuItem.IsChecked = _settings.ToolPanelVisible;
        ToolsToggleButton.IsChecked = _settings.ToolPanelVisible;
        ToolTabs.SelectedIndex = _settings.SelectedToolTab;
        ToolColumn.MinWidth = _settings.ToolPanelVisible ? 280 : 0;
        ToolColumn.Width = _settings.ToolPanelVisible ? new GridLength(Math.Max(280, _settings.ToolPanelWidth)) : new GridLength(0);
        ToolSplitterColumn.Width = _settings.ToolPanelVisible ? new GridLength(5) : new GridLength(0);
        ToolPanel.Visibility = _settings.ToolPanelVisible ? Visibility.Visible : Visibility.Collapsed;

        ResultsMenuItem.IsChecked = _settings.ResultPanelVisible;
        ResultRow.MinHeight = _settings.ResultPanelVisible ? 120 : 0;
        ResultRow.Height = _settings.ResultPanelVisible ? new GridLength(Math.Max(120, _settings.ResultPanelHeight)) : new GridLength(0);
        ResultSplitterRow.Height = _settings.ResultPanelVisible ? new GridLength(5) : new GridLength(0);
        ResultPanel.Visibility = _settings.ResultPanelVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Help_Click(object sender, RoutedEventArgs e) => ShowHelpWindow();

    private static int SelectedNumber(ComboBox comboBox) => int.TryParse((comboBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var result) ? result : 0;

    private static int CountLines(string text)
    {
        var count = 1;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                count++;
                if (index + 1 < text.Length && text[index + 1] == '\n') index++;
            }
            else if (text[index] == '\n')
            {
                count++;
            }
        }
        return count;
    }

    private static void SelectComboItem(ComboBox comboBox, string value)
    {
        foreach (var candidate in comboBox.Items)
        {
            var display = candidate is ComboBoxItem item ? item.Content?.ToString() : candidate?.ToString();
            var family = (candidate as FontChoice)?.FamilyName;
            if (string.Equals(display, value, StringComparison.OrdinalIgnoreCase) || string.Equals(family, value, StringComparison.OrdinalIgnoreCase)
                || value == "맑은 고딕" && family == "Malgun Gothic") { comboBox.SelectedItem = candidate; return; }
        }
    }

}
