using System.Text;
using MyTextEditor.Core;
using MyTextEditor.Core.Models;

var tests = new (string Name, Func<Task> Run)[]
{
    ("현재 폴더 비교·하위 진입·버퍼 재사용·오류·취소", FolderCompareTests.Run),
    ("18개 텍스트 정리 반복·경계 감사", TransformAuditTests.Run),
    ("명시적 인코딩 로드·BOM·무손실 저장", ExplicitEncodingTests.Run),
    ("범위 Diff 원문 매핑과 취소", RangeDiffTests.Run),
    ("단어 탐색 방향 순환 Unicode 경계", SearchWorkflowTests.Occurrences),
    ("폴더 검색 인코딩 패턴 문맥 오류 취소", SearchWorkflowTests.FolderSearch),
    ("중첩 AND/OR와 제외 검색", TestNestedSearch),
    ("검색 옵션과 문맥", TestSearchOptionsAndContext),
    ("머리/꼬리 자르기", TestHeadAndTailTrim),
    ("사이 지우기", TestRemoveBetween),
    ("치환 및 공백 정리", TestReplaceAndWhitespace),
    ("정리 범위 미리보기와 할당 한도", TransformAllocationTests.Run),
    ("중복/빈 줄 정리", TestLineCleanup),
    ("특정 문장 포함 줄 삭제", TestRemoveLinesContaining),
    ("포함 줄 삭제 경계와 줄바꿈 보존", TestRemoveLinesContainingBoundaries),
    ("추출 및 삭제", TestExtractAndDelete),
    ("UTF-8/UTF-16/CP949 파일 보존", TestFileEncoding),
    ("표현 불가능 문자 저장 차단", TestEncodingLossPrevention),
    ("안전한 파일 교체와 임시 파일 정리", TestSafeFileReplacement),
    ("외부 변경·삭제·새 파일 충돌 시 원본 보존", TestSaveConflict),
    ("다른 프로그램이 기록 중인 로그 읽기와 검색", TestActiveLog),
    ("사이 내용만 남기기", TestKeepBetween),
    ("Unicode 글자 수 자르기", TestUnicodeCharacterRemoval),
    ("접두/접미 추가", TestPrefixAndSuffix),
    ("구분자 분리와 줄 합치기", TestSplitAndJoin),
    ("줄번호 추가와 제거", TestLineNumbers),
    ("UTF-8 직접 로드 버퍼", TestUtf8LoadBuffer),
    ("UTF-16/CP949 UTF-8 변환 버퍼", TestTranscodedLoadBuffer),
    ("손상된 인코딩은 편집 버퍼에서 대체 문자로 표시", TestMalformedEncodingBuffer),
    ("범위 기반 검색과 기존 API 회귀", TestRangeSearch),
    ("Diff 기본 블록과 인라인 범위", TestDiffBlocksAndInlineSpans),
    ("Diff 옵션과 원본 줄 매핑", TestDiffOptionsAndLineMapping),
    ("Diff 줄바꿈과 끝 개행", TestDiffNewLinesAndTerminalNewLine),
    ("Diff 블록 양방향 병합", TestDiffBlockMerge),
    ("Diff 전체 및 연속 병합", TestDiffApplyAllAndSequentialMerge),
    ("Diff 5만 줄 성능", TestDiffPerformance),
    ("Diff 대규모 교체 및 정확한 매칭", DiffOptimizationTests.Run),
    ("매크로 순서와 검색 대상 추적", MacroTests.SequenceAndTracking),
    ("매크로 분할 합치기와 대상 유지", MacroTests.SplitJoinTracking),
    ("매크로 삭제 중복과 연속 번호", MacroTests.DeleteDedupAndNumbers),
    ("매크로 빈 결과와 검색 재평가", MacroTests.EmptyResultsAndSearch),
    ("매크로 Unicode 줄바꿈과 로그", MacroTests.UnicodeAndNewlines),
    ("매크로 검증 취소와 단계 통계", MacroTests.ValidationAndCancellation),
    ("매크로 JSON 왕복과 잘못된 입력", MacroTests.JsonRoundtrip),
    ("매크로 범위 기반 처리 회귀", MacroTests.RangeProcessing),
    ("매크로 대용량 할당 한도", MacroTests.AllocationBudget)
};

var failed = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}");
    }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} tests passed");
return failed == 0 ? 0 : 1;

static Task TestNestedSearch()
{
    var condition = new ConditionGroup(ConditionOperator.All,
    [
        new ConditionGroup(ConditionOperator.Any,
        [
            new TextCondition(TextConditionKind.Contains, "AAA"),
            new TextCondition(TextConditionKind.Contains, "BBB")
        ]),
        new TextCondition(TextConditionKind.DoesNotContain, "CC")
    ]);
    var results = new TextSearchEngine().Search("AAA good\r\nBBB CC\r\nnone", condition);
    Assert.Equal(1, results.Count);
    Assert.Equal(1, results[0].LineNumber);
    return Task.CompletedTask;
}

static Task TestSearchOptionsAndContext()
{
    var condition = new TextCondition(TextConditionKind.Contains, "cat");
    var engine = new TextSearchEngine();
    Assert.Equal(2, engine.Search("before\ncat\nconcatenate\nafter", condition).Count);
    var result = engine.Search("before\ncat\nconcatenate\nafter", condition,
        new SearchOptions(MatchCase: true, WholeWord: true, ContextLines: 1));
    Assert.Equal(1, result.Count);
    Assert.SequenceEqual(new[] { 1, 2, 3 }, result[0].Context.Select(item => item.LineNumber));
    Assert.Equal(0, engine.Search("AAA", new TextCondition(TextConditionKind.Contains, " ")).Count);
    return Task.CompletedTask;
}

static Task TestHeadAndTailTrim()
{
    var service = new TextTransformService();
    var head = service.Trim("앞AAA내용\r\n기준없음", new TrimOptions(TrimOperation.RemoveBefore, "AAA"));
    Assert.Equal("AAA내용\r\n기준없음", head.Text);
    Assert.Equal(1, head.Summary.ChangedLines);
    Assert.Equal(1, head.Summary.SkippedLines);
    var tail = service.Trim("내용BBB뒤", new TrimOptions(TrimOperation.RemoveAfter, "BBB", KeepStartMarker: false));
    Assert.Equal("내용", tail.Text);
    return Task.CompletedTask;
}

static Task TestRemoveBetween()
{
    var service = new TextTransformService();
    var kept = service.Trim("앞AAA삭제BBB뒤", new TrimOptions(TrimOperation.RemoveBetween, "AAA", "BBB"));
    Assert.Equal("앞AAABBB뒤", kept.Text);
    var removed = service.Trim("앞AAA삭제BBB뒤",
        new TrimOptions(TrimOperation.RemoveBetween, "AAA", "BBB", false, false));
    Assert.Equal("앞뒤", removed.Text);
    var missing = service.Trim("BBB앞AAA", new TrimOptions(TrimOperation.RemoveBetween, "AAA", "BBB"));
    Assert.Equal(TextChangeStatus.Skipped, missing.Preview[0].Status);
    return Task.CompletedTask;
}

static Task TestReplaceAndWhitespace()
{
    var service = new TextTransformService();
    Assert.Equal("xx", service.Replace("AaAA", "aa", "x").Text);
    Assert.Equal("한글\r\ntext", service.TrimWhitespace("  한글 \r\n\ttext\t").Text);
    return Task.CompletedTask;
}

static Task TestLineCleanup()
{
    var service = new TextTransformService();
    Assert.Equal("A\r\nB", service.RemoveDuplicateLines("A\r\na\r\nB").Text);
    Assert.Equal("A\r\nB", service.RemoveBlankLines("A\r\n  \r\nB").Text);
    Assert.Equal("A\r\n\r\nB", service.CollapseBlankLines("A\r\n\r\n \r\nB").Text);
    return Task.CompletedTask;
}

static Task TestRemoveLinesContaining()
{
    var service = new TextTransformService();
    var text = "유지할 한글\r\n오류: 연결 실패\r\nERROR: timeout\r\nerror: retry\r\n\r\n마지막 줄";

    var korean = service.RemoveLinesContaining(text, "연결 실패");
    Assert.Equal("유지할 한글\r\nERROR: timeout\r\nerror: retry\r\n\r\n마지막 줄", korean.Text);
    Assert.Equal(1, korean.Summary.ChangedLines);
    Assert.Equal(TextChangeStatus.Changed, korean.Preview[1].Status);
    Assert.Equal(string.Empty, korean.Preview[1].ResultText);

    var ignoreCase = service.RemoveLinesContaining("ERROR: timeout\nerror: retry\n정상", "error", newLine: "\n");
    Assert.Equal("정상", ignoreCase.Text);
    Assert.Equal(2, ignoreCase.Summary.ChangedLines);

    var matchCase = service.RemoveLinesContaining("ERROR: timeout\nerror: retry\n정상", "error", true, "\n");
    Assert.Equal("ERROR: timeout\n정상", matchCase.Text);

    var blankLine = service.RemoveLinesContaining("첫째\r\n\r\n셋째", "찾을 문장");
    Assert.Equal("첫째\r\n\r\n셋째", blankLine.Text);
    Assert.Equal(0, blankLine.Summary.ChangedLines);
    Assert.Equal(TextChangeStatus.Unchanged, blankLine.Preview[1].Status);

    var trailingNewLine = service.RemoveLinesContaining("삭제 문장\n유지\n", "삭제", newLine: "\n");
    Assert.Equal("유지\n", trailingNewLine.Text);
    Assert.Equal(2, trailingNewLine.Preview.Count);

    Assert.Throws<ArgumentException>(() => service.RemoveLinesContaining("내용", string.Empty));
    return Task.CompletedTask;
}

static Task TestRemoveLinesContainingBoundaries()
{
    var service = new TextTransformService();
    foreach (var newLine in new[] { "\r\n", "\n", "\r" })
    {
        Assert.Equal($"둘{newLine}셋",
            service.RemoveLinesContaining($"삭제{newLine}둘{newLine}셋", "삭제", newLine: newLine).Text);
        Assert.Equal($"첫{newLine}셋",
            service.RemoveLinesContaining($"첫{newLine}삭제{newLine}셋", "삭제", newLine: newLine).Text);
        Assert.Equal($"첫{newLine}둘",
            service.RemoveLinesContaining($"첫{newLine}둘{newLine}삭제", "삭제", newLine: newLine).Text);

        Assert.Equal($"둘{newLine}셋{newLine}",
            service.RemoveLinesContaining($"삭제{newLine}둘{newLine}셋{newLine}", "삭제", newLine: newLine).Text);
        Assert.Equal($"첫{newLine}셋{newLine}",
            service.RemoveLinesContaining($"첫{newLine}삭제{newLine}셋{newLine}", "삭제", newLine: newLine).Text);
        Assert.Equal($"첫{newLine}둘{newLine}",
            service.RemoveLinesContaining($"첫{newLine}둘{newLine}삭제{newLine}", "삭제", newLine: newLine).Text);

        Assert.Equal(string.Empty,
            service.RemoveLinesContaining("삭제", "삭제", newLine: newLine).Text);
        Assert.Equal(string.Empty,
            service.RemoveLinesContaining($"삭제{newLine}", "삭제", newLine: newLine).Text);
        Assert.Equal(string.Empty,
            service.RemoveLinesContaining($"삭제1{newLine}삭제2", "삭제", newLine: newLine).Text);
        Assert.Equal(string.Empty,
            service.RemoveLinesContaining($"삭제1{newLine}삭제2{newLine}", "삭제", newLine: newLine).Text);

        var onlyLine = service.RemoveLinesContaining($"삭제{newLine}", "삭제", newLine: newLine);
        Assert.Equal(1, onlyLine.Preview.Count);
        Assert.Equal(1, onlyLine.Summary.ChangedLines);

        var unchanged = $"첫{newLine}둘{newLine}";
        Assert.Equal(unchanged,
            service.RemoveLinesContaining(unchanged, "없음", newLine: newLine).Text);
    }

    return Task.CompletedTask;
}

static Task TestExtractAndDelete()
{
    var service = new TextTransformService();
    var text = "one\r\ntwo\r\nthree\r\nfour";
    Assert.Equal("one\r\ntwo\r\nthree", service.ExtractLines(text, [2], 1).Text);
    Assert.Equal("one\r\nthree", service.DeleteLines(text, [2, 4]).Text);
    return Task.CompletedTask;
}

static async Task TestFileEncoding()
{
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    var service = new DocumentFileService();
    var directory = Path.Combine(Path.GetTempPath(), "MyTextEditor.Core.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        var cases = new (string Name, Encoding Encoding, bool Bom, string NewLine)[]
        {
            ("utf8.txt", new UTF8Encoding(false, true), false, "\n"),
            ("utf16.txt", new UnicodeEncoding(false, true, true), true, "\r\n"),
            ("cp949.txt", Encoding.GetEncoding(949), false, "\r\n")
        };
        foreach (var item in cases)
        {
            var path = Path.Combine(directory, item.Name);
            var body = item.Encoding.GetBytes($"가나다{item.NewLine}ABC");
            var bytes = item.Bom ? item.Encoding.GetPreamble().Concat(body).ToArray() : body;
            await File.WriteAllBytesAsync(path, bytes);
            var document = await service.LoadAsync(path);
            Assert.Equal(item.NewLine, document.NewLine);
            Assert.Equal("가나다" + item.NewLine + "ABC", document.Text);
            document.Text = "가나다\r\nABC";
            await service.SaveAsync(document);
            Assert.SequenceEqual(bytes, await File.ReadAllBytesAsync(path));
        }
    }
    finally
    {
        Directory.Delete(directory, true);
    }
}

static async Task TestEncodingLossPrevention()
{
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    var service = new DocumentFileService();
    var document = new DocumentState
    {
        Text = "emoji 😀",
        Encoding = Encoding.GetEncoding(949),
        HasByteOrderMark = false
    };
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt");
    await Assert.ThrowsAsync<DocumentEncodingException>(() => service.SaveAsync(document, path));
    Assert.False(File.Exists(path));
}

static async Task TestSafeFileReplacement()
{
    var service = new DocumentFileService();
    var directory = Path.Combine(Path.GetTempPath(), "MyTextEditor.Core.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        var path = Path.Combine(directory, "document.txt");
        await File.WriteAllTextAsync(path, "기존 내용", new UTF8Encoding(false));
        var document = new DocumentState
        {
            FilePath = path,
            Text = "새 내용\r\n두 번째 줄",
            Encoding = new UTF8Encoding(false, true),
            HasByteOrderMark = false,
            NewLine = "\n",
            IsModified = true
        };

        await service.SaveAsync(document);

        Assert.Equal("새 내용\n두 번째 줄", await File.ReadAllTextAsync(path, new UTF8Encoding(false, true)));
        Assert.False(document.IsModified);
        Assert.Equal(0, Directory.GetFiles(directory, "*.tmp").Length);

        document.Text = "저장되면 안 됨 😀";
        document.Encoding = Encoding.GetEncoding(949);
        document.IsModified = true;
        await Assert.ThrowsAsync<DocumentEncodingException>(() => service.SaveAsync(document));
        Assert.Equal("새 내용\n두 번째 줄", await File.ReadAllTextAsync(path, new UTF8Encoding(false, true)));
        Assert.True(document.IsModified);
        Assert.Equal(0, Directory.GetFiles(directory, "*.tmp").Length);

        var newPath = Path.Combine(directory, "new-document.txt");
        var newDocument = new DocumentState { Text = "새 파일", IsModified = true };
        await service.SaveAsync(newDocument, newPath);
        Assert.Equal("새 파일", await File.ReadAllTextAsync(newPath, new UTF8Encoding(false, true)));
        Assert.Equal(Path.GetFullPath(newPath), newDocument.FilePath);
        Assert.False(newDocument.IsModified);
        Assert.Equal(0, Directory.GetFiles(directory, "*.tmp").Length);
    }
    finally
    {
        Directory.Delete(directory, true);
    }
}

static async Task TestSaveConflict()
{
    var directory = Directory.CreateTempSubdirectory();
    var path = Path.Combine(directory.FullName, new string('a', 225) + ".txt");
    var service = new DocumentFileService();
    var document = new DocumentState { FilePath = path, Text = "내 수정", IsModified = true };
    try
    {
        var missing = FileSyncStamp.Read(path);
        await File.WriteAllTextAsync(path, "외부");
        await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(document, expectedDestination: missing));
        var old = FileSyncStamp.Read(path);
        await File.AppendAllTextAsync(path, " 변경");
        await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(document, expectedDestination: old));
        Assert.Equal("외부 변경", await File.ReadAllTextAsync(path));
        File.Delete(path);
        await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(document, expectedDestination: old));
        Assert.True(document.IsModified);
        Assert.Equal(0, directory.GetFiles().Length);
        await service.SaveAsync(document, expectedDestination: missing);
        Assert.Equal("내 수정", await File.ReadAllTextAsync(path));
        Assert.False(document.IsModified);
    }
    finally { directory.Delete(true); }
}

static async Task TestActiveLog()
{
    var directory = Directory.CreateTempSubdirectory();
    var path = Path.Combine(directory.FullName, "active.log");
    try
    {
        await using var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await writer.WriteAsync("기록 중"u8.ToArray());
        await writer.FlushAsync();
        var document = await new DocumentFileService().LoadAsync(path);
        Assert.Equal("기록 중", document.Text);
        var result = await new FolderTextSearchService().SearchAsync(directory.FullName,
            new TextCondition(TextConditionKind.Contains, "기록"));
        Assert.Equal(0, result.Failures.Count);
        Assert.Equal("기록 중", result.Files.Single().Matches.Single().Text);
    }
    finally { directory.Delete(true); }
}

static Task TestKeepBetween()
{
    var service = new TextTransformService();
    var keepMarkers = service.Trim("앞[시작]내용[끝]뒤[끝]",
        new TrimOptions(TrimOperation.KeepBetween, "[시작]", "[끝]"));
    Assert.Equal("[시작]내용[끝]", keepMarkers.Text);

    var removeMarkers = service.Trim("앞AAA내용BBB뒤",
        new TrimOptions(TrimOperation.KeepBetween, "AAA", "BBB", false, false));
    Assert.Equal("내용", removeMarkers.Text);

    var keepStartOnly = service.Trim("앞AAA내용BBB뒤",
        new TrimOptions(TrimOperation.KeepBetween, "AAA", "BBB", true, false));
    Assert.Equal("AAA내용", keepStartOnly.Text);

    var missing = service.Trim("앞AAA내용", new TrimOptions(TrimOperation.KeepBetween, "AAA", "BBB"));
    Assert.Equal("앞AAA내용", missing.Text);
    Assert.Equal(TextChangeStatus.Skipped, missing.Preview[0].Status);
    return Task.CompletedTask;
}

static Task TestUnicodeCharacterRemoval()
{
    var service = new TextTransformService();
    const string family = "👨‍👩‍👧‍👦";
    const string combined = "e\u0301";
    var text = "한" + family + combined + "글";
    Assert.Equal(combined + "글",
        service.RemoveCharacters(text, 2, CharacterRemovalSide.Left).Text);
    Assert.Equal("한" + family,
        service.RemoveCharacters(text, 2, CharacterRemovalSide.Right).Text);
    Assert.Equal(string.Empty,
        service.RemoveCharacters("가😀", 5, CharacterRemovalSide.Left).Text);
    Assert.Equal(text,
        service.RemoveCharacters(text, 0, CharacterRemovalSide.Right).Text);
    return Task.CompletedTask;
}

static Task TestPrefixAndSuffix()
{
    var service = new TextTransformService();
    var text = "첫째\r\n\r\n  \r\n셋째";
    Assert.Equal("> 첫째\r\n\r\n  \r\n> 셋째", service.AddPrefix(text, "> ").Text);
    Assert.Equal("첫째!\r\n!\r\n  !\r\n셋째!", service.AddSuffix(text, "!", true).Text);
    Assert.Equal(2, service.AddPrefix(text, "> ").Summary.SkippedLines);
    return Task.CompletedTask;
}

static Task TestSplitAndJoin()
{
    var service = new TextTransformService();
    var split = service.SplitByDelimiter(" A |||| B ", "||", "\n");
    Assert.Equal(" A \n\n B ", split.Text);
    Assert.Equal(1, split.Summary.ChangedLines);

    var joined = service.JoinLines(" A \n\n B ", "||");
    Assert.Equal(" A |||| B ", joined.Text);
    Assert.Equal("abc", service.SplitByDelimiter("abc", ",").Text);
    return Task.CompletedTask;
}

static Task TestLineNumbers()
{
    var service = new TextTransformService();
    var text = "alpha\r\n\r\n beta ";
    var numbered = service.AddLineNumbers(text, 7, " | ");
    Assert.Equal("7 | alpha\r\n\r\n8 |  beta ", numbered.Text);
    Assert.Equal(text, service.RemoveLineNumbers(numbered.Text, " | ").Text);

    var includingBlank = service.AddLineNumbers(text, -1, ")", true);
    Assert.Equal("-1)alpha\r\n0)\r\n1) beta ", includingBlank.Text);
    Assert.Equal(text, service.RemoveLineNumbers(includingBlank.Text, ")").Text);

    var overlappingSeparator = service.AddLineNumbers("alpha", -1, "-");
    Assert.Equal("alpha", service.RemoveLineNumbers(overlappingSeparator.Text, "-").Text);

    var foreign = service.RemoveLineNumbers("번호)text\r\n12-other", ")");
    Assert.Equal("번호)text\r\n12-other", foreign.Text);
    Assert.Equal(2, foreign.Summary.SkippedLines);
    return Task.CompletedTask;
}

static async Task TestUtf8LoadBuffer()
{
    var service = new DocumentFileService();
    var directory = Path.Combine(Path.GetTempPath(), "MyTextEditor.Core.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        const string text = "한글😀\0값\n둘째";
        var body = new UTF8Encoding(false, true).GetBytes(text);
        var withoutBomPath = Path.Combine(directory, "utf8.txt");
        await File.WriteAllBytesAsync(withoutBomPath, body);
        var withoutBom = await service.LoadBufferAsync(withoutBomPath);
        Assert.SequenceEqual(body, withoutBom.Utf8Buffer.ToArray());
        Assert.False(withoutBom.HasByteOrderMark);
        Assert.Equal(65001, withoutBom.OriginalEncoding.CodePage);
        Assert.Equal("\n", withoutBom.NewLine);
        Assert.Equal(Path.GetFullPath(withoutBomPath), withoutBom.FilePath);

        var withBomPath = Path.Combine(directory, "utf8-bom.txt");
        await File.WriteAllBytesAsync(withBomPath, Encoding.UTF8.GetPreamble().Concat(body).ToArray());
        var withBom = await service.LoadBufferAsync(withBomPath);
        Assert.SequenceEqual(body, withBom.Utf8Buffer.ToArray());
        Assert.True(withBom.HasByteOrderMark);
        Assert.Equal(text, new UTF8Encoding(false, true).GetString(withBom.Utf8Buffer.Span));
    }
    finally
    {
        Directory.Delete(directory, true);
    }
}

static async Task TestTranscodedLoadBuffer()
{
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    var service = new DocumentFileService();
    var directory = Path.Combine(Path.GetTempPath(), "MyTextEditor.Core.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        const string unicodeText = "한글😀\0값\r\n둘째";
        var utf16 = new UnicodeEncoding(false, true, true);
        var utf16Path = Path.Combine(directory, "utf16.txt");
        await File.WriteAllBytesAsync(utf16Path,
            utf16.GetPreamble().Concat(utf16.GetBytes(unicodeText)).ToArray());
        var utf16Buffer = await service.LoadBufferAsync(utf16Path);
        Assert.Equal(unicodeText, new UTF8Encoding(false, true).GetString(utf16Buffer.Utf8Buffer.Span));
        Assert.Equal(1200, utf16Buffer.OriginalEncoding.CodePage);
        Assert.True(utf16Buffer.HasByteOrderMark);
        Assert.Equal("\r\n", utf16Buffer.NewLine);

        const string koreanText = "가나다\0ABC\r끝";
        var cp949 = Encoding.GetEncoding(949,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var cp949Path = Path.Combine(directory, "cp949.txt");
        await File.WriteAllBytesAsync(cp949Path, cp949.GetBytes(koreanText));
        var cp949Buffer = await service.LoadBufferAsync(cp949Path);
        Assert.Equal(koreanText, new UTF8Encoding(false, true).GetString(cp949Buffer.Utf8Buffer.Span));
        Assert.Equal(949, cp949Buffer.OriginalEncoding.CodePage);
        Assert.False(cp949Buffer.HasByteOrderMark);
        Assert.Equal("\r", cp949Buffer.NewLine);
    }
    finally
    {
        Directory.Delete(directory, true);
    }
}

static async Task TestMalformedEncodingBuffer()
{
    var service = new DocumentFileService();
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt");
    try
    {
        foreach (var kind in new[] { DocumentEncodingKind.Utf8Bom, DocumentEncodingKind.Utf16Le,
                     DocumentEncodingKind.Utf16Be, DocumentEncodingKind.Utf8 })
        {
            var encoding = DocumentEncodings.GetEncoding(kind);
            byte[] invalid = kind switch
            {
                DocumentEncodingKind.Utf16Le => [0x00, 0xD8],
                DocumentEncodingKind.Utf16Be => [0xD8, 0x00],
                _ => [0xFF]
            };
            byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("한글😀\0"), .. invalid, .. encoding.GetBytes("\n끝")];
            await File.WriteAllBytesAsync(path, bytes);
            var buffer = await service.LoadBufferAsync(path);
            Assert.True(buffer.HasDecodingReplacements);
            Assert.Equal("한글😀\0\uFFFD\n끝", new UTF8Encoding(false, true).GetString(buffer.Utf8Buffer.Span));
            Assert.Equal(kind, DocumentEncodings.FromEncoding(buffer.OriginalEncoding, buffer.HasByteOrderMark));
            Assert.Equal("\n", buffer.NewLine);
            Assert.SequenceEqual(bytes, await File.ReadAllBytesAsync(path));
            await Assert.ThrowsAsync<DecoderFallbackException>(() => service.LoadAsync(path));
        }
    }
    finally
    {
        File.Delete(path);
    }
}

static Task TestRangeSearch()
{
    const string text = "첫줄\r\n한글 AAA😀\nNUL\0AAA\r마지막";
    var condition = new TextCondition(TextConditionKind.Contains, "AAA");
    var options = new SearchOptions(ContextLines: 1);
    var engine = new TextSearchEngine();
    var ranges = engine.SearchRanges(text, condition, options);
    var materialized = engine.Search(text, condition, options);

    Assert.Equal(2, ranges.Count);
    Assert.Equal("한글 AAA😀", text.Substring(ranges[0].Range.Start, ranges[0].Range.Length));
    Assert.Equal("NUL\0AAA", text.Substring(ranges[1].Range.Start, ranges[1].Range.Length));
    Assert.SequenceEqual(new[] { 1, 2, 3 }, ranges[0].Context.Select(item => item.LineNumber));
    Assert.SequenceEqual(materialized.Select(item => item.LineNumber), ranges.Select(item => item.LineNumber));
    Assert.SequenceEqual(materialized.Select(item => item.Text),
        ranges.Select(item => text.Substring(item.Range.Start, item.Range.Length)));
    Assert.Equal("NUL\0AAA", materialized[1].Text);
    return Task.CompletedTask;
}

static Task TestDiffBlocksAndInlineSpans()
{
    var engine = new TextDiffEngine();
    var modified = engine.Compare("alpha\nhello old world\nomega", "alpha\nhello new world\nomega");
    Assert.Equal(1, modified.Blocks.Count);
    Assert.Equal(DiffBlockKind.Modified, modified.Blocks[0].Kind);
    Assert.Equal(2, modified.Blocks[0].LeftStartLine);
    Assert.Equal(2, modified.Blocks[0].RightStartLine);
    Assert.Equal("hello old world", modified.Blocks[0].Lines[0].LeftText);
    Assert.True(modified.Blocks[0].Lines[0].LeftChanges.Count > 0);
    Assert.True(modified.Blocks[0].Lines[0].RightChanges.Count > 0);
    foreach (var span in modified.Blocks[0].Lines[0].LeftChanges)
        Assert.True(span.Start >= 0 && span.Start + span.Length <= "hello old world".Length);
    Assert.Equal(1, modified.ModifiedLines);
    Assert.SequenceEqual(new[] { 1, 2, 3, 4 }, modified.ScrollAnchors.Select(anchor => anchor.LeftLineNumber).Distinct());

    var added = engine.Compare("a\nz", "a\nnew\nz");
    Assert.Equal(DiffBlockKind.Added, added.Blocks[0].Kind);
    Assert.Equal(0, added.Blocks[0].LeftLineCount);
    Assert.Equal(1, added.Blocks[0].RightLineCount);
    Assert.Equal(1, added.AddedLines);

    var deleted = engine.Compare("a\nold\nz", "a\nz");
    Assert.Equal(DiffBlockKind.Deleted, deleted.Blocks[0].Kind);
    Assert.Equal(1, deleted.DeletedLines);

    var multiple = engine.Compare("a\nold1\nkeep\nold2\nz", "a\nnew1\nkeep\nnew2\nz");
    Assert.Equal(2, multiple.Blocks.Count);

    var unicode = engine.Compare("상태 😀 완료", "상태 😃 완료").Blocks[0].Lines[0];
    foreach (var span in unicode.LeftChanges.Concat(unicode.RightChanges))
    {
        var text = unicode.LeftChanges.Contains(span) ? unicode.LeftText! : unicode.RightText!;
        Assert.False(span.Start > 0 && span.Start < text.Length &&
            char.IsHighSurrogate(text[span.Start - 1]) && char.IsLowSurrogate(text[span.Start]));
        var end = span.Start + span.Length;
        Assert.False(end > 0 && end < text.Length &&
            char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]));
    }
    return Task.CompletedTask;
}

static Task TestDiffOptionsAndLineMapping()
{
    var engine = new TextDiffEngine();
    Assert.False(engine.Compare("  Alpha\t beta  ", "alpha beta",
        new DiffOptions(IgnoreWhitespace: true, IgnoreCase: true)).HasDifferences);
    Assert.True(engine.Compare("  Alpha\t beta  ", "alpha beta").HasDifferences);

    var ignoredBlank = engine.Compare("head\n\nOLD\ntail", "head\nNEW\ntail",
        new DiffOptions(IgnoreEmptyLines: true));
    Assert.Equal(3, ignoredBlank.Blocks[0].LeftStartLine);
    Assert.Equal(2, ignoredBlank.Blocks[0].RightStartLine);
    Assert.Equal(3, ignoredBlank.Blocks[0].Lines[0].LeftLineNumber);
    Assert.False(engine.Compare("a\n\n b", "a\n b", new DiffOptions(IgnoreEmptyLines: true)).HasDifferences);
    return Task.CompletedTask;
}

static Task TestDiffNewLinesAndTerminalNewLine()
{
    var engine = new TextDiffEngine();
    Assert.False(engine.Compare("가\r\n나\r\n", "가\n나\n").HasDifferences);
    Assert.False(engine.Compare("가\r나\r", "가\n나\n").HasDifferences);

    var terminal = engine.Compare("a\n", "a");
    Assert.Equal(1, terminal.Blocks.Count);
    Assert.True(terminal.Blocks[0].IsTerminalNewLineChange);
    Assert.True(terminal.LeftHasTerminalNewLine);
    Assert.False(terminal.RightHasTerminalNewLine);

    var emptyToNewLine = engine.Compare(string.Empty, "\n");
    Assert.Equal(1, emptyToNewLine.Blocks.Count);
    Assert.True(emptyToNewLine.Blocks[0].IsTerminalNewLineChange);
    Assert.Equal(0, emptyToNewLine.AddedLines);
    return Task.CompletedTask;
}

static Task TestDiffBlockMerge()
{
    var engine = new TextDiffEngine();
    var merger = new TextMergeService();
    const string left = "a\r\nLEFT\r\nz\r\n";
    const string right = "a\nRIGHT\nz\n";
    var block = engine.Compare(left, right).Blocks[0];

    var leftToRight = merger.ApplyBlock(left, right, block, DiffSide.Left, "\r\n", "\n");
    Assert.Equal("a\nLEFT\nz\n", leftToRight.RightText);
    Assert.Equal(left, leftToRight.LeftText);
    Assert.Equal(DiffSide.Right, leftToRight.ChangedSide);

    var rightToLeft = merger.ApplyBlock(left, right, block, DiffSide.Right, "\r\n", "\n");
    Assert.Equal("a\r\nRIGHT\r\nz\r\n", rightToLeft.LeftText);

    const string withExtra = "a\nextra\nz";
    const string withoutExtra = "a\nz";
    var deletion = engine.Compare(withExtra, withoutExtra).Blocks[0];
    Assert.Equal(withoutExtra, merger.ApplyBlock(withExtra, withoutExtra, deletion, DiffSide.Right).LeftText);
    Assert.Equal(withExtra, merger.ApplyBlock(withExtra, withoutExtra, deletion, DiffSide.Left).RightText);

    var terminal = engine.Compare("a\r\n", "a").Blocks[0];
    Assert.Equal("a\n", merger.ApplyBlock("a\r\n", "a", terminal, DiffSide.Left, "\r\n", "\n").RightText);
    var emptyTerminal = engine.Compare(string.Empty, "\n").Blocks[0];
    Assert.Equal("\n", merger.ApplyBlock(string.Empty, "\n", emptyTerminal, DiffSide.Right, "\n", "\n").LeftText);
    Assert.Equal("a\n", merger.ApplyBlock("a\n\n", "a\n", engine.Compare("a\n\n", "a\n").Blocks[0],
        DiffSide.Right, "\n", "\n").LeftText);
    return Task.CompletedTask;
}

static Task TestDiffApplyAllAndSequentialMerge()
{
    var engine = new TextDiffEngine();
    var merger = new TextMergeService();
    var all = merger.ApplyAll("가\r\n나\r\n", "old\n", DiffSide.Left, "\r\n", "\n");
    Assert.Equal("가\n나\n", all.RightText);
    Assert.Equal("가\r\n나\r\n", all.LeftText);

    var left = "a\nLEFT1\nkeep\nLEFT2\nz";
    var right = "a\nright1\nkeep\nright2\nz";
    var first = engine.Compare(left, right).Blocks[0];
    right = merger.ApplyBlock(left, right, first, DiffSide.Left).RightText;
    var remaining = engine.Compare(left, right);
    Assert.Equal(1, remaining.Blocks.Count);
    right = merger.ApplyBlock(left, right, remaining.Blocks[0], DiffSide.Left).RightText;
    Assert.Equal(left, right);
    Assert.False(engine.Compare(left, right).HasDifferences);
    return Task.CompletedTask;
}

static Task TestDiffPerformance()
{
    var leftLines = Enumerable.Range(1, 50_000).Select(index => $"{index:D5} 일반 로그 내용").ToArray();
    var rightLines = leftLines.ToArray();
    for (var index = 0; index < rightLines.Length; index += 500)
        rightLines[index] += " 변경";

    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    var result = new TextDiffEngine().Compare(string.Join('\n', leftLines), string.Join('\n', rightLines));
    stopwatch.Stop();
    Assert.Equal(100, result.Blocks.Count);
    Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3));
    Console.WriteLine($"  50,000-line diff: {stopwatch.Elapsed.TotalMilliseconds:F0}ms");
    return Task.CompletedTask;
}

static class Assert
{
    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected <{expected}> but was <{actual}>.");
    }

    public static void False(bool actual)
    {
        if (actual) throw new InvalidOperationException("Expected false but was true.");
    }

    public static void True(bool actual)
    {
        if (!actual) throw new InvalidOperationException("Expected true but was false.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual)) throw new InvalidOperationException("Sequences differ.");
    }

    public static void Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    public static async Task ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
