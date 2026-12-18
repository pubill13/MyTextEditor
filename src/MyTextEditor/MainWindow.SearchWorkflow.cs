using System.IO;
using System.Windows;
using System.Windows.Controls;
using MyTextEditor.Core;
using MyTextEditor.Core.Models;
using MyTextEditor.Models;
using ListBox = System.Windows.Controls.ListBox;
using Forms = System.Windows.Forms;
using Clipboard = System.Windows.Clipboard;
using MessageBox = System.Windows.MessageBox;

namespace MyTextEditor;

public partial class MainWindow
{
    private readonly FolderTextSearchService _folderSearch = new();
    private CancellationTokenSource? _folderSearchCancellation;

    private async void DocumentTabMenuClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DocumentViewModel document)
            await CloseDocumentAsync(document);
    }

    private async void DocumentTabMenuCloseOthers_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DocumentViewModel keep)
            await CloseDocumentSetAsync(Documents.Where(document => document != keep).ToArray());
    }

    private async void DocumentTabMenuCloseAll_Click(object sender, RoutedEventArgs e) =>
        await CloseAllDocumentsAsync();

    private void DocumentTabMenuCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DocumentViewModel { FilePath: { } path })
            Clipboard.SetText(path);
    }

    private async Task CloseDocumentSetAsync(IReadOnlyList<DocumentViewModel> targets)
    {
        if (_windowClosed || _closingInProgress || _documentTransferRunning || _closingAllDocuments ||
            _pendingFileOpens > 0 || _closingDocuments.Count > 0 || _savingDocuments.Count > 0 || _encodingReloads.Count > 0) return;
        _closingAllDocuments = true;
        try
        {
            var approvedVersions = CaptureCloseVersions(targets.Where(Documents.Contains));
            foreach (var document in targets.Where(document => Documents.Contains(document) && document.IsModified))
            {
                SelectDocument(document);
                var answer = MessageBox.Show(this, $"'{document.DisplayName}'의 변경 내용을 저장할까요?",
                    "탭 닫기", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel || answer == MessageBoxResult.Yes &&
                    !await SaveDocumentCoreAsync(document, false, allowClosing: true)) return;
                approvedVersions[document] = CloseVersion(document);
            }
            if (!CloseVersionsMatch(approvedVersions)) return;
            foreach (var document in targets.Where(Documents.Contains))
                if (!await DiscardRecoveryAsync(document)) return;
            if (!CloseVersionsMatch(approvedVersions)) return;
            foreach (var document in targets.Where(Documents.Contains))
                RemoveDocument(document);
        }
        finally { _closingAllDocuments = false; }
    }

    private void SearchTabMenuClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SearchResultSession session)
            CloseSearchSession(session);
    }

    private void SearchTabMenuCloseOthers_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SearchResultSession keep)
            foreach (var session in SearchSessions.Where(item => item != keep).ToArray())
                CloseSearchSession(session);
    }

    private void SearchTabMenuCloseAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var session in SearchSessions.ToArray()) CloseSearchSession(session);
    }

    private void SearchTabMenuCopyCondition_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SearchResultSession session)
            Clipboard.SetText(session.ConditionSummary);
    }

    private void SearchMode_Changed(object sender, RoutedEventArgs e)
    {
        if (ConditionInputsPanel is not null)
        {
            UpdateConditionSummary();
            if (UseConditionSearchCheck.IsChecked == true) SimpleAllBox.Focus();
        }
    }

    private void FolderPattern_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) => NormalizeFolderPattern();

    private void NormalizeFolderPattern()
    {
        var normalized = FolderSearchOptions.NormalizeEmptyPatterns(FolderPatternBox.Text);
        if (normalized == FolderPatternBox.Text) return;
        FolderPatternBox.Text = normalized;
        StatusMessage.Text = "파일 형식이 비어 있어 기본 목록으로 복원했습니다.";
    }

    private void LiteralFindBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        FindOccurrence(e.KeyboardDevice.Modifiers == System.Windows.Input.ModifierKeys.Shift);
    }

    private void ClearLiteralFind_Click(object sender, RoutedEventArgs e)
    {
        LiteralFindBox.Clear();
        LiteralFindBox.Focus();
    }

    private void FindOccurrence_Click(object sender, RoutedEventArgs e)
    {
        LiteralFindBox.Focus();
        FindOccurrence(false);
    }

    private void FindOccurrence(bool previous)
    {
        if (_windowClosed || _closingInProgress || CurrentEditor is not { } editor ||
            string.IsNullOrEmpty(LiteralFindBox.Text)) return;
        var keepInputFocus = LiteralFindBox.IsKeyboardFocusWithin;
        var owner = keepInputFocus ? Window.GetWindow(LiteralFindBox) : this;
        UseConditionSearchCheck.IsChecked = false;
        var found = editor.FindOccurrence(LiteralFindBox.Text, MatchCaseCheck.IsChecked == true,
            WholeWordCheck.IsChecked == true, previous, out var wrapped, focusEditor: !keepInputFocus);
        if (!found)
        {
            StatusMessage.Text = $"'{LiteralFindBox.Text}'을(를) 찾지 못했습니다.";
            ShowNoSearchResults(owner);
            return;
        }
        StatusMessage.Text = wrapped ? (previous ? "문서 끝에서 이어서 찾았습니다." : "문서 처음부터 이어서 찾았습니다.")
            : $"{editor.CurrentLine + 1:N0}번째 줄에서 찾았습니다.";
    }

    private Window? SearchDialogOwner(object sender) => sender is DependencyObject source ? Window.GetWindow(source) : this;

    private void ShowNoSearchResults(Window? owner, int fileFailures = 0)
    {
        if (_windowClosed || _closingInProgress) return;
        var message = "일치하는 항목이 없습니다.";
        if (fileFailures > 0) message += $"\n읽지 못했거나 검색 중에 변경된 파일이 {fileFailures:N0}개 있습니다.";
        MessageBox.Show(owner is { IsVisible: true } ? owner : this, message, "검색 결과",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void SearchOpenDocuments_Click(object sender, RoutedEventArgs e)
    {
        if (_windowClosed || _closingInProgress || Documents.Count == 0 || _folderSearchCancellation is not null) return;
        var owner = SearchDialogOwner(sender);
        using var cancellation = new CancellationTokenSource();
        _folderSearchCancellation = cancellation;
        CancelFolderSearchButton.Visibility = Visibility.Visible;
        try
        {
            var condition = ActiveSearchCondition();
            var options = CurrentSearchOptions();
            var search = CaptureSearch(options);
            var documents = Documents.ToArray();
            var groups = new List<(SearchResultSource, IReadOnlyList<SearchResult>)>();
            UpdateConditionSummary();
            for (var index = 0; index < documents.Length; index++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (_windowClosed || _closingInProgress) return;
                var document = documents[index];
                if (!Documents.Contains(document)) continue;
                StatusMessage.Text = $"열린 파일 검색 중 · {index + 1:N0}/{documents.Length:N0} · {document.DisplayName}";
                var source = new SearchResultSource
                {
                    DisplayName = document.DisplayName, FilePath = document.FilePath,
                    Document = document, DocumentRevision = document.ContentRevision
                };
                // Keep only matching lines, rather than a second full UTF-16 copy of every open file.
                var text = document.Text;
                var results = await Task.Run(() => SearchOpenDocumentMatches(text, condition, options, cancellation.Token), cancellation.Token);
                groups.Add((source, results));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (_windowClosed || _closingInProgress) return;
            var count = groups.Sum(group => group.Item2.Count);
            await AddMultiSourceSessionAsync($"열린 파일 · {ShortSearchSummary(search.Summary)} · {count:N0}",
                $"열린 문서 {groups.Count:N0}개에서 {count:N0}개 일치 · 결과를 누르면 해당 문서로 이동",
                search.Summary, groups, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_windowClosed || _closingInProgress) return;
            RecordRecentSearch(search);
            StatusMessage.Text = $"열린 파일에서 {count:N0}개를 찾았습니다.";
            if (count == 0) ShowNoSearchResults(owner);
        }
        catch (OperationCanceledException) { StatusMessage.Text = "열린 파일 검색을 중단했습니다."; }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            StatusMessage.Text = exception.Message;
        }
        finally
        {
            _folderSearchCancellation = null;
            CancelFolderSearchButton.Visibility = Visibility.Collapsed;
            UpdateConditionSummary();
        }
    }

    private void FolderSearchMode_Changed(object sender, RoutedEventArgs e)
    {
        if (FolderSearchOptionsPanel is null) return;
        FolderSearchOptionsPanel.Visibility = FolderSearchCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateConditionSummary();
    }

    private void SearchFolderPath_Changed(object sender, TextChangedEventArgs e)
    {
        if (ConditionInputsPanel is not null) UpdateConditionSummary();
    }

    private void ChooseSearchFolder_Click(object sender, RoutedEventArgs e)
    {
        using var picker = new Forms.FolderBrowserDialog
        {
            Description = "검색할 폴더 선택",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(SearchFolderPathBox.Text) ? SearchFolderPathBox.Text
                : CurrentDocument?.FilePath is { } path ? Path.GetDirectoryName(path) ?? string.Empty : string.Empty
        };
        if (picker.ShowDialog() == Forms.DialogResult.OK) SearchFolderPathBox.Text = picker.SelectedPath;
    }

    private void UseCurrentDocumentFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = CurrentDocument?.FilePath;
        var folder = path is null ? null : Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusMessage.Text = "현재 문서가 저장된 파일이 없어 폴더를 자동 설정할 수 없습니다.";
            return;
        }
        SearchFolderPathBox.Text = folder;
        StatusMessage.Text = $"현재 문서 폴더를 검색 폴더로 설정했습니다: {folder}";
    }

    private async void SearchFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_windowClosed || _closingInProgress) return;
        NormalizeFolderPattern();
        if (_folderSearchCancellation is not null) return;
        var owner = SearchDialogOwner(sender);
        var folder = SearchFolderPathBox.Text;
        if (!Directory.Exists(folder))
        {
            StatusMessage.Text = "검색할 폴더를 선택하세요. 폴더가 이동하거나 삭제되었는지도 확인하세요.";
            return;
        }
        try
        {
            var condition = ActiveSearchCondition();
            var options = CurrentSearchOptions();
            var search = CaptureSearch(options);
            using var cancellation = new CancellationTokenSource();
            _folderSearchCancellation = cancellation;
            CancelFolderSearchButton.Visibility = Visibility.Visible;
            UpdateConditionSummary();
            StatusMessage.Text = $"{folder} 폴더 검색 중…";
            var searchCompleted = false;
            var progress = new Progress<FolderSearchProgress>(update =>
            {
                if (!searchCompleted && !_windowClosed && !_closingInProgress && !cancellation.IsCancellationRequested)
                    StatusMessage.Text = $"폴더 검색 중 · {update.FilesScanned:N0}개 파일 · {update.MatchingLines:N0}개 일치";
            });
            var result = await _folderSearch.SearchAsync(folder, condition, options,
                new FolderSearchOptions(IncludeSubfoldersCheck.IsChecked == true, FolderPatternBox.Text), progress, cancellation.Token);
            searchCompleted = true;
            cancellation.Token.ThrowIfCancellationRequested();
            if (_windowClosed || _closingInProgress) return;
            var groups = result.Files.Select(file =>
                (Source: new SearchResultSource { DisplayName = Path.GetFileName(file.FilePath), FilePath = file.FilePath,
                    FileLength = file.Length, LastWriteTimeUtc = file.LastWriteUtc }, Matches: file.Matches)).ToArray();
            var count = groups.Sum(group => group.Matches.Count);
            await AddMultiSourceSessionAsync($"폴더 · {ShortSearchSummary(search.Summary)} · {count:N0}",
                $"{folder} · 검사 {result.FilesScanned:N0}개 · 일치 {count:N0}개 · 실패 {result.Failures.Count:N0}개",
                search.Summary, groups, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_windowClosed || _closingInProgress) return;
            if (result.Failures.Count > 0)
                StatusMessage.Text = $"검색 완료 · {count:N0}개 일치 · 읽기 실패/변경 {result.Failures.Count:N0}개: {string.Join("; ", result.Failures.Take(3).Select(f => Path.GetFileName(f.FilePath) + " " + f.Message))}";
            else StatusMessage.Text = $"검색 완료 · {result.FilesScanned:N0}개 파일 · {count:N0}개 일치";
            RecordRecentSearch(search);
            if (count == 0) ShowNoSearchResults(owner, result.Failures.Count);
        }
        catch (OperationCanceledException) { StatusMessage.Text = "폴더 검색을 중단했습니다."; }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            StatusMessage.Text = $"폴더 검색 실패: {exception.Message}";
        }
        finally
        {
            _folderSearchCancellation = null;
            CancelFolderSearchButton.Visibility = Visibility.Collapsed;
            UpdateConditionSummary();
        }
    }

    private void CancelFolderSearch_Click(object sender, RoutedEventArgs e) => _folderSearchCancellation?.Cancel();

    private ConditionNode ActiveSearchCondition() => UseConditionSearchCheck.IsChecked == true
        ? BuildSimpleCondition() : new TextCondition(TextConditionKind.Contains, LiteralFindBox.Text);

    private SearchOptions CurrentSearchOptions() => new(MatchCaseCheck.IsChecked == true,
        WholeWordCheck.IsChecked == true, SelectedNumber(ContextLinesCombo));

    private string ActiveSearchSummary() => UseConditionSearchCheck.IsChecked == true ? ConditionSummaryText.Text : LiteralFindBox.Text;

    private static string ShortSearchSummary(string summary)
    {
        if (summary.Length <= 28) return summary;
        return summary[..(char.IsHighSurrogate(summary[27]) ? 27 : 28)] + "…";
    }

    private IReadOnlyList<SearchResult> SearchOpenDocumentMatches(string text, ConditionNode condition,
        SearchOptions options, CancellationToken cancellationToken)
    {
        // Multi-file results show matches only. Do not allocate unused context strings (including
        // a second copy of every matching line) via the compatibility Search API.
        var ranges = _searchEngine.SearchRanges(text, condition, options with { ContextLines = 0 }, cancellationToken);
        var matches = new List<SearchResult>(ranges.Count);
        foreach (var range in ranges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            matches.Add(new SearchResult(range.LineNumber, text.Substring(range.Range.Start, range.Range.Length), []));
        }
        return matches;
    }

    private async Task NavigateExternalResultAsync(ListBox list, SearchResultRow row)
    {
        if (_windowClosed || _closingInProgress) return;
        if (row.Source is not { } source) return;
        if (source.Document is { } document)
        {
            if (!Documents.Contains(document) || document.ContentRevision != source.DocumentRevision)
            {
                StatusMessage.Text = "원본 문서가 바뀌거나 닫혀 이동할 수 없습니다.";
                return;
            }
            SelectDocument(document);
            document.Editor.GoToLine(row.LineNumber, focusEditor: false);
            list.Focus();
            return;
        }
        if (source.Snapshot is { } snapshot)
        {
            if (!IsSnapshotCurrent(snapshot))
            {
                StatusMessage.Text = "원본 문서가 바뀌거나 닫혀 이동할 수 없습니다.";
                return;
            }
            SelectDocument(snapshot.Source);
            snapshot.Source.Editor.GoToLine(row.LineNumber, focusEditor: false);
            list.Focus();
            return;
        }
        if (source.FilePath is not { } filePath) return;
        try
        {
            var file = new FileInfo(filePath);
            if (!file.Exists || file.Length != source.FileLength || file.LastWriteTimeUtc != source.LastWriteTimeUtc)
            {
                StatusMessage.Text = $"{source.DisplayName}: 검색 후 파일이 변경되었습니다. 다시 검색해 주세요.";
                return;
            }
            var opened = Documents.FirstOrDefault(document => string.Equals(document.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (opened is { IsModified: true })
            {
                StatusMessage.Text = $"{source.DisplayName}: 열린 문서가 수정되어 검색 당시 위치로 이동할 수 없습니다.";
                return;
            }
            await OpenFileAsync(filePath);
            if (_windowClosed || _closingInProgress) return;
            opened = Documents.FirstOrDefault(document => string.Equals(document.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (opened is null) return;
            SelectDocument(opened);
            opened.Editor.GoToLine(row.LineNumber, focusEditor: false);
            list.Focus();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusMessage.Text = $"{source.DisplayName}: {exception.Message}";
        }
    }

    private static IEnumerable<SearchResultRow> SourceRows(SearchResultSource source, IReadOnlyList<SearchResult> matches)
    {
        // Both lists are in line order. Overlapping windows can include an upcoming match
        // as a neighbour, so use the source's match list to classify each line once.
        var lastLine = 0;
        var nextMatch = 0;
        foreach (var match in matches)
        {
            if (match.Context.Count == 0)
            {
                // Open-document searches intentionally collect only the matched lines.
                yield return new SearchResultRow(match.LineNumber, match.Text) { Source = source };
                continue;
            }
            foreach (var line in match.Context)
            {
                if (line.LineNumber <= lastLine) continue;
                lastLine = line.LineNumber;
                var isMatch = nextMatch < matches.Count && matches[nextMatch].LineNumber == lastLine;
                if (isMatch) nextMatch++;
                yield return new SearchResultRow(lastLine, line.Text, !isMatch) { Source = source };
            }
        }
    }

    private async Task AddMultiSourceSessionAsync(string title, string description, string summary,
        IEnumerable<(SearchResultSource Source, IReadOnlyList<SearchResult> Matches)> groups, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_windowClosed || _closingInProgress) return;
        var session = new SearchResultSession { Title = title, ToolTip = $"{summary}\n{description}", ConditionSummary = summary, Description = description };
        var retainedSources = new List<SearchResultSource>();
        foreach (var (source, matches) in groups)
        {
            foreach (var row in SourceRows(source, matches))
            {
                session.Rows.Add(row);
                if (session.Rows.Count % 2048 == 0)
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_windowClosed || _closingInProgress) return;
                }
            }
            retainedSources.Add(source);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (_windowClosed || _closingInProgress) return;
        foreach (var source in retainedSources)
            if (source.Snapshot is { } snapshot) snapshot.ReferenceCount++;
        SearchSessions.Add(session);
        SearchResultTabs.SelectedItem = session;
        ShowSearchResults();
        RefreshSearchSessionState();
    }
}
