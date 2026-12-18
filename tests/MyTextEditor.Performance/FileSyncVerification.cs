using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MyTextEditor;
using MyTextEditor.Models;
using MyTextEditor.Services;
using Application = System.Windows.Application;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

internal static class FileSyncVerification
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string DemoStart = "[000] 누적 로그 시연 시작\r\n";
    private const string FirstLogEntry = "[001] 기록 프로그램이 파일을 열어 둔 상태\r\n";
    private const string NextLogEntry = "[002] 확인창이 열린 동안 추가한 로그\r\n";
    private const string AppendedLog = FirstLogEntry + NextLogEntry;

    public static int Run(bool liveDemo = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "OmniEdit-file-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "external.log");
        File.WriteAllText(file, liveDemo ? DemoStart : "초기 AAA\r\n두 번째 😀", new UTF8Encoding(false));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(ThemePalette.Get("Light").CreateResources());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OmniEdit;component/Themes/Controls.xaml", UriKind.Relative) });
        var window = new MainWindow { ShowInTaskbar = liveDemo, Topmost = liveDemo };
        Set(window, "_settingsReady", false);
        Field<DispatcherTimer>(window, "_settingsSaveTimer").Stop();
        Field<DispatcherTimer>(window, "_fileSyncTimer").Stop();
        var confirmation = typeof(MainWindow).Assembly.GetType("MyTextEditor.Services.ExternalChangeConfirmation")!
            .GetProperty("ConfirmOverride", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousConfirmation = confirmation.GetValue(null);
        var approve = true;
        var prompts = 0;
        var lastWarning = false;
        Action? duringConfirmation = null;
        confirmation.SetValue(null, new Func<Window, string, bool, bool>((owner, _, dirty) =>
        {
            Require(ReferenceEquals(owner, window), "Reload confirmation must belong to the document window");
            prompts++;
            lastWarning = dirty;
            var action = duringConfirmation;
            duringConfirmation = null;
            action?.Invoke();
            return approve;
        }));
        try
        {
            if (liveDemo) window.Title = "OmniEdit · 누적 로그 다시 읽기 시연";
            window.Show();
            if (liveDemo) window.Activate();
            Toggle(window, false);
            WaitFor(window.OpenStartupFilesAsync([file]));
            var document = window.Documents.Single();
            if (liveDemo)
            {
                Toggle(window, true);
                VerifyLogAppendDuringConfirmation(window, document, file, confirmation, liveDemo);
                window.Title = "OmniEdit · ‘예’ 한 번으로 로그 [001]·[002] 반영 완료";
                Console.WriteLine("PASS live demo: the real dialog approved both log entries and the editor shows the updated text.");
                WaitFor(Task.Delay(TimeSpan.FromSeconds(45)));
                return 0;
            }
            File.WriteAllText(file, "OFF 중 외부 변경 AAA", new UTF8Encoding(false));
            Poll(window);
            Require(document.Text.StartsWith("초기", StringComparison.Ordinal), "OFF must preserve loaded document");

            Toggle(window, true);
            Poll(window);
            Require(document.Text == "OFF 중 외부 변경 AAA" && !document.IsModified, "ON must reload clean external changes");
            var firstRevision = document.ContentRevision;
            Require(firstRevision > 0, "External reload must advance revision");
            Require(prompts == 1 && !lastWarning, "Clean external changes must ask before reload without a discard warning");

            approve = false;
            File.WriteAllText(file, "거절한 외부 변경 AAA", new UTF8Encoding(false));
            Poll(window);
            var declinedPrompts = prompts;
            Require(document.ContentRevision == firstRevision && declinedPrompts == 2 && !lastWarning,
                "Declining a clean reload must preserve the buffer and revision");
            Poll(window);
            Require(prompts == declinedPrompts, "The same declined file version must not prompt again");
            approve = true;
            File.WriteAllText(file, "다음 외부 변경 AAA", new UTF8Encoding(false));
            Poll(window);
            Require(prompts == declinedPrompts + 1 && document.Text == "다음 외부 변경 AAA",
                "A new file version must ask again after a declined version");

            Field<System.Windows.Controls.CheckBox>(window, "FolderSearchCheck").IsChecked = false;
            Field<System.Windows.Controls.CheckBox>(window, "UseConditionSearchCheck").IsChecked = false;
            Field<TextBox>(window, "LiteralFindBox").Text = "AAA";
            Call(window, "Search_Click", window, new RoutedEventArgs());
            var snapshotRevision = window.SearchSessions.Last().Snapshot!.Revision;
            File.WriteAllText(file, "세 번째 상태\nUTF-16 한글 😀", Encoding.Unicode);
            Poll(window);
            Require(document.ContentRevision > snapshotRevision, "Search snapshots must become stale after reload");
            Require(document.Text == "세 번째 상태\nUTF-16 한글 😀" && document.NewLine == "\n" &&
                document.Encoding.CodePage == Encoding.Unicode.CodePage && document.HasByteOrderMark,
                "Reload must preserve detected UTF-16 and line endings");

            document.Editor.ReplaceAll("저장하지 않은 내 수정");
            File.WriteAllText(file, "외부 충돌 내용", new UTF8Encoding(false));
            approve = false;
            Poll(window);
            Require(document.Text == "저장하지 않은 내 수정" && document.IsModified,
                "Declining a dirty reload must preserve local content and Undo");
            Require(lastWarning, "Reloading a dirty document must warn about discarding local edits");
            Require(Field<System.Windows.Controls.TextBlock>(window, "StatusMessage").Text.Contains("수정 내용", StringComparison.Ordinal),
                "Dirty conflict must be reported");
            document.Editor.Undo();
            Require(!document.IsModified, "Undo to save point must be clean");
            declinedPrompts = prompts;
            approve = true;
            Poll(window);
            Require(prompts == declinedPrompts && document.Text == "세 번째 상태\nUTF-16 한글 😀",
                "Undo must not silently approve a previously declined file version");
            WaitFor((Task)Call(window, "ReloadExternalFileAsync")!);
            Require(prompts == declinedPrompts + 1 && document.Text == "외부 충돌 내용",
                "Manual reload must allow retrying a declined file version");

            document.Editor.ReplaceAll("승인 전에 남아 있는 내 수정");
            File.WriteAllText(file, "승인한 충돌 내용", new UTF8Encoding(false));
            Poll(window);
            Require(lastWarning && document.Text == "승인한 충돌 내용" && !document.IsModified && !document.Editor.CanUndo,
                "Approved dirty reload must replace the buffer cleanly and discard the old Undo history");

            File.Delete(file);
            Poll(window);
            Require(document.Text == "승인한 충돌 내용", "Deletion must preserve buffer");
            File.WriteAllText(file, "재생성됨", new UTF8Encoding(false));
            Poll(window);
            Require(document.Text == "재생성됨", "Recreated file must reload");

            VerifyLogAppendDuringConfirmation(window, document, file, confirmation, liveDemo: false);

            File.WriteAllText(file, "잠긴 외부 변경 내용", new UTF8Encoding(false));
            var beforeLockedPrompts = prompts;
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Poll(window);
                WaitFor((Task)Call(window, "PollFileChangesAsync")!);
                Require(document.Text == AppendedLog, "Locked file must preserve buffer");
            }
            Require(prompts == beforeLockedPrompts + 1, "A stable locked file must ask once before the read failure");
            Poll(window);
            Require(document.Text == "잠긴 외부 변경 내용" && prompts == beforeLockedPrompts + 1,
                "An approved read must apply after the temporary lock clears without another prompt");

            const string persistentlyLockedText = "계속 잠겨 있는 외부 변경 내용";
            File.WriteAllText(file, persistentlyLockedText, new UTF8Encoding(false));
            beforeLockedPrompts = prompts;
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Poll(window);
                for (var attempt = 0; attempt < 10; attempt++) WaitFor((Task)Call(window, "PollFileChangesAsync")!);
                Require(Field<System.Windows.Controls.TextBlock>(window, "StatusMessage").Text.Contains("외부 변경을 읽지 못했습니다", StringComparison.Ordinal),
                    "A persistent lock must report failure after the retry limit");
            }
            Poll(window);
            Require(document.Text == "잠긴 외부 변경 내용" && prompts == beforeLockedPrompts + 1,
                "An exhausted retry must keep the current buffer without prompting again");
            WaitFor((Task)Call(window, "ReloadExternalFileAsync")!);
            Require(document.Text == persistentlyLockedText && prompts == beforeLockedPrompts + 2,
                "Manual reload must retry a failed file version successfully");

            Toggle(window, false);
            File.WriteAllText(file, "자동 감시 OFF 중 수동 변경", new UTF8Encoding(false));
            approve = false;
            WaitFor((Task)Call(window, "ReloadExternalFileAsync")!);
            Require(document.Text == persistentlyLockedText, "Declining manual reload must preserve the buffer while monitoring is OFF");
            approve = true;
            WaitFor((Task)Call(window, "ReloadExternalFileAsync")!);
            Require(document.Text == "자동 감시 OFF 중 수동 변경", "Manual reload must work while monitoring is OFF");
            Toggle(window, true);

            document.Editor.ReplaceAll("직접 저장한 내용");
            WaitFor((Task)Call(window, "SaveDocumentAsync", document, false)!);
            var savedRevision = document.ContentRevision;
            Poll(window);
            Require(document.ContentRevision == savedRevision && document.Editor.CanUndo,
                "Own save must not cause reload and discard Undo");

            Toggle(window, false);
            const string external = "다른 프로그램에서 저장한 최신 파일입니다.";
            File.WriteAllText(file, external, new UTF8Encoding(false));
            document.Editor.ReplaceAll("저장 충돌 확인용 편집");
            Task<bool> Save() => (Task<bool>)Call(window, "SaveDocumentAsync", document, false)!;
            DocumentDisplayVerification.WithDialogResponse(window, 7, () =>
            {
                var save = Save();
                WaitFor(save);
                Require(!save.Result && File.ReadAllText(file) == external && document.IsModified,
                    "Declining overwrite must preserve both versions even with monitoring disabled");
            });
            document.Editor.ReplaceAll("직접 저장한 내용");
            DocumentDisplayVerification.WithDialogResponse(window, 6, () =>
            {
                var save = Save();
                WaitFor(save);
                Require(save.Result && File.ReadAllText(file) == document.Text && !document.IsModified,
                    "Approving overwrite must save the buffer and clear dirty state");
            });
            Toggle(window, true);
            Poll(window);
            Require(document.Editor.CanUndo, "Approved overwrite must update the baseline and preserve Undo");
            Console.WriteLine("PASS overwrite declined/approved while monitoring is off");

            File.WriteAllText(file, "비동기 진행 중 OFF", new UTF8Encoding(false));
            WaitFor((Task)Call(window, "PollFileChangesAsync")!);
            WaitFor(Task.Delay(550));
            var inFlight = (Task)Call(window, "PollFileChangesAsync")!;
            Toggle(window, false);
            WaitFor(inFlight);
            Require(document.Text == "직접 저장한 내용", "Turning OFF must cancel pending reload application");
            Toggle(window, true);
            Poll(window);
            Require(document.Text == "비동기 진행 중 OFF", "Turning ON again must resume after a cancelled poll");
            var otherFile = Path.Combine(directory, "inactive.log");
            File.WriteAllText(otherFile, "다른 문서", new UTF8Encoding(false));
            WaitFor(window.OpenStartupFilesAsync([otherFile]));
            var other = window.Documents.Single(item => item.FilePath == otherFile);
            File.WriteAllText(file, "비활성 문서 최신 내용", new UTF8Encoding(false));
            Poll(window);
            Require(document.Text == "비동기 진행 중 OFF", "Inactive documents must not reload their full content");
            Call(window, "SelectDocument", document);
            Poll(window);
            Require(document.Text == "비활성 문서 최신 내용", "Selecting pending document must reload it");

            File.WriteAllText(file, "탭 전환 후에도 승인한 변경", new UTF8Encoding(false));
            duringConfirmation = () => Call(window, "SelectDocument", other);
            Poll(window);
            Require(document.Text == "탭 전환 후에도 승인한 변경" && other.Text == "다른 문서",
                "Approval must reload the originally prompted document even if the active tab changes");
            Call(window, "SelectDocument", document);

            File.WriteAllText(file, "읽기 전용 해제 후 반영", new UTF8Encoding(false));
            duringConfirmation = () => document.Editor.IsReadOnly = true;
            Poll(window);
            Require(document.Text == "탭 전환 후에도 승인한 변경" && document.Editor.IsReadOnly,
                "Temporary editor lock must defer reload without marking it applied");
            var beforeUnlockPrompts = prompts;
            document.Editor.IsReadOnly = false;
            Poll(window);
            Require(document.Text == "읽기 전용 해제 후 반영" && prompts == beforeUnlockPrompts,
                "An approved version must apply once the editor is writable");

            File.WriteAllText(file, "기록 중 첫 변경", new UTF8Encoding(false));
            WaitFor((Task)Call(window, "PollFileChangesAsync")!);
            Require(document.Text == "읽기 전용 해제 후 반영", "First observation must defer until stable");
            File.WriteAllText(file, "기록 중 두 번째 변경", new UTF8Encoding(false));
            WaitFor((Task)Call(window, "PollFileChangesAsync")!);
            Require(document.Text == "읽기 전용 해제 후 반영", "Changing stamp must restart stable wait");
            Poll(window);
            Require(document.Text == "기록 중 두 번째 변경", "Stable latest content must apply");

            foreach (var guardName in new[] { "_savingDocuments", "_closingDocuments", "_encodingReloads" })
            {
                var guard = Field<HashSet<DocumentViewModel>>(window, guardName);
                var before = document.ContentRevision;
                File.WriteAllText(file, guardName, new UTF8Encoding(false));
                guard.Add(document);
                try { Poll(window); }
                finally { guard.Remove(document); }
                Require(document.ContentRevision == before, guardName + " must prevent external reload");
                Poll(window);
                Require(document.Text == guardName, "Reload must resume after " + guardName);
            }

            File.WriteAllText(file, "동시 편집 중 외부 변경", new UTF8Encoding(false));
            duringConfirmation = () => document.Editor.ReplaceAll("승인 중 추가한 편집");
            Poll(window);
            Require(document.Text == "승인 중 추가한 편집", "Editing during approval must invalidate that approval and preserve local content");
            var invalidatedPrompts = prompts;
            Poll(window);
            Require(document.Text == "승인 중 추가한 편집" && prompts == invalidatedPrompts,
                "An invalidated approval must not overwrite later edits on the next poll");
            document.Editor.Undo();
            WaitFor((Task)Call(window, "ReloadExternalFileAsync")!);
            Require(document.Text == "동시 편집 중 외부 변경", "Manual retry after an invalidated approval must reload");

            File.WriteAllText(file, "승인 후 읽는 중 외부 변경", new UTF8Encoding(false));
            duringConfirmation = () => Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Send,
                new Action(() => document.Editor.ReplaceAll("승인 후 읽는 중 추가 편집")));
            Poll(window);
            Require(document.Text == "승인 후 읽는 중 추가 편집" && document.IsModified,
                "Editing after approval while asynchronous I/O is pending must preserve the new local edit");
            invalidatedPrompts = prompts;
            Poll(window);
            Require(document.Text == "승인 후 읽는 중 추가 편집" && prompts == invalidatedPrompts,
                "A read invalidated by later edits must not reuse its approval");
            document.Editor.Undo();
            WaitFor((Task)Call(window, "ReloadExternalFileAsync")!);

            File.WriteAllText(file, "확인 중 디스크 변경 전", new UTF8Encoding(false));
            duringConfirmation = () => File.WriteAllText(file, "확인 중 디스크 변경 후 새 버전", new UTF8Encoding(false));
            var beforeDiskRacePrompts = prompts;
            Poll(window);
            Require(document.Text == "확인 중 디스크 변경 후 새 버전" && prompts == beforeDiskRacePrompts + 1,
                "Approval must load the latest file even when it changed after the dialog was shown");
            Poll(window);
            Require(prompts == beforeDiskRacePrompts + 1, "The version applied after approval must become the new baseline");

            VerifyLargeReloads(window, document, file);

            File.WriteAllText(file, "종료 중 외부 변경", new UTF8Encoding(false));
            var closingPoll = (Task)Call(window, "PollFileChangesAsync")!;
            var beforeStop = document.ContentRevision;
            Call(window, "StopFileSync");
            WaitFor(closingPoll);
            Require(document.ContentRevision == beforeStop, "Stopping file sync must cancel pending application");
            Console.WriteLine("PASS file sync real Yes dialog with shared writer, bounded lock retries, confirmation/decline, dirty warning/approved discard, manual OFF/decline/failure retry, approval edit/disk races, revision/encoding, guards, deletion/recreation, own-save Undo, inactive/stability, pending OFF/stop, 30/100/300MB");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            throw;
        }
        finally
        {
            confirmation.SetValue(null, previousConfirmation);
            Call(window, "StopFileSync");
            Field<DispatcherTimer>(window, "_settingsSaveTimer").Stop();
            window.Hide();
            foreach (var document in window.Documents) document.Editor.ReleaseResources();
            Set(window, "_allowClose", true);
            window.Close();
            app.Shutdown();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void VerifyLogAppendDuringConfirmation(MainWindow window, DocumentViewModel document, string file,
        PropertyInfo confirmation, bool liveDemo)
    {
        var testConfirmation = confirmation.GetValue(null);
        var timer = Field<DispatcherTimer>(window, "_fileSyncTimer");
        using var writer = new FileStream(file, liveDemo ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
        writer.Write(Encoding.UTF8.GetBytes(FirstLogEntry));
        writer.Flush(flushToDisk: true);
        confirmation.SetValue(null, null);
        try
        {
            const int yes = 6;
            DocumentDisplayVerification.WithDialogResponse(window, yes, () =>
            {
                if (liveDemo)
                {
                    timer.Start();
                    WaitFor(Task.Delay(TimeSpan.FromSeconds(8)));
                }
                else Poll(window);
            }, () =>
            {
                if (liveDemo) Thread.Sleep(TimeSpan.FromSeconds(3));
                writer.Write(Encoding.UTF8.GetBytes(NextLogEntry));
                writer.Flush(flushToDisk: true);
            });
        }
        finally
        {
            timer.Stop();
            confirmation.SetValue(null, testConfirmation);
        }
        var status = Field<System.Windows.Controls.TextBlock>(window, "StatusMessage").Text;
        var expected = liveDemo ? DemoStart + AppendedLog : AppendedLog;
        Require(document.Text == expected && !document.IsModified,
            $"Clicking Yes must reload log entries appended while the confirmation was open. {status}");
    }

    private static void VerifyLargeReloads(MainWindow window, DocumentViewModel document, string file)
    {
        var chunk = Encoding.UTF8.GetBytes(new string('x', 999) + "\n");
        foreach (var megabytes in new[] { 30, 100, 300 })
        {
            var bytes = megabytes * 1_000_000;
            using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read))
                for (var remaining = bytes; remaining > 0; remaining -= chunk.Length) stream.Write(chunk);
            var before = document.ContentRevision;
            Poll(window);
            var measurement = typeof(MainWindow).GetProperty("LastFileSyncMeasurement", Private)!.GetValue(window)!;
            var actualBytes = (long)measurement.GetType().GetProperty("Utf8Bytes")!.GetValue(measurement)!;
            Require(document.ContentRevision > before && !document.IsModified && actualBytes == bytes &&
                document.Editor.LineCount == bytes / chunk.Length + 1,
                $"{megabytes}MB external reload must apply the complete buffer cleanly");
            Console.WriteLine($"file-sync {megabytes}MB: {measurement}");
        }
    }

    private static void Toggle(MainWindow window, bool enabled)
    {
        Field<System.Windows.Controls.Primitives.ToggleButton>(window, "SyncFilesMenuItem").IsChecked = enabled;
        Call(window, "SyncFiles_Click", window, new RoutedEventArgs());
        Field<DispatcherTimer>(window, "_fileSyncTimer").Stop();
    }
    private static void Poll(MainWindow window)
    {
        WaitFor((Task)Call(window, "PollFileChangesAsync")!);
        WaitFor(Task.Delay(550));
        WaitFor((Task)Call(window, "PollFileChangesAsync")!);
    }
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Private)!.GetValue(target)!;
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, Private)!.SetValue(target, value);
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Private)!.Invoke(target, args);
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private static void WaitFor(Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException("File sync verification timed out");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }
}

