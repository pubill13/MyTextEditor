using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;

namespace MyTextEditor.Help;

public partial class HelpWindow : Window
{
    private readonly IReadOnlyList<HelpTopic> _topics = HelpCatalog.Topics;
    private readonly HelpWindowPlacement? _initialPlacement;
    private bool _loaded;
    private HelpTopic? _selectedTopic;

    public HelpWindow(HelpWindowPlacement? placement = null)
    {
        _initialPlacement = placement;
        InitializeComponent();
        ShowTopics(_topics);
    }

    public event Action<HelpWindowPlacement>? PlacementChangedByUser;

    public HelpWindowPlacement CurrentPlacement => new(ActualWidth, ActualHeight, Left, Top);

    public void FocusSearch()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public void NavigateToTopic(string topicIdOrTitle)
    {
        var topic = _topics.FirstOrDefault(item => string.Equals(item.Id, topicIdOrTitle, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Title, topicIdOrTitle, StringComparison.CurrentCultureIgnoreCase));
        if (topic is null)
            return;
        SearchBox.Clear();
        SelectTopic(topic);
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyInitialPlacement();
        _loaded = true;
    }

    private void ApplyInitialPlacement()
    {
        if (_initialPlacement is null)
            return;

        if (double.IsFinite(_initialPlacement.Width))
            Width = Math.Max(MinWidth, _initialPlacement.Width);
        if (double.IsFinite(_initialPlacement.Height))
            Height = Math.Max(MinHeight, _initialPlacement.Height);

        if (_initialPlacement.Left is not double left || _initialPlacement.Top is not double top ||
            !double.IsFinite(left) || !double.IsFinite(top))
            return;

        var visibleLeft = Math.Clamp(left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120);
        var visibleTop = Math.Clamp(top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = visibleLeft;
        Top = visibleTop;
    }

    private void Window_PlacementChanged(object? sender, EventArgs e)
    {
        if (_loaded && WindowState == WindowState.Normal)
            PlacementChangedByUser?.Invoke(CurrentPlacement);
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FocusSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var filtered = HelpCatalog.Search(_topics, SearchBox.Text);
        ClearSearchButton.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowTopics(filtered);
    }

    private void ShowTopics(IReadOnlyList<HelpTopic> topics)
    {
        var previous = _selectedTopic;
        var expandedCategories = TopicList.Items.Cast<TreeViewItem>().Where(item => item.IsExpanded)
            .Select(item => (string)item.Tag).ToHashSet();
        TopicList.Items.Clear();
        foreach (var group in topics.GroupBy(topic => topic.Category)
                     .OrderBy(group => Array.IndexOf(HelpCatalog.Categories.ToArray(), group.Key)))
        {
            var category = new TreeViewItem
            {
                Header = new TextBlock { Text = group.Key, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                Tag = group.Key,
                IsExpanded = !string.IsNullOrWhiteSpace(SearchBox.Text) || expandedCategories.Count == 0 || expandedCategories.Contains(group.Key)
            };
            foreach (var topic in group)
                category.Items.Add(new TreeViewItem
                {
                    Header = new TextBlock { Text = topic.Title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,3,4,3) },
                    Tag = topic
                });
            TopicList.Items.Add(category);
        }
        NoResultsPanel.Visibility = topics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TopicScroll.Visibility = topics.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (topics.Count == 0)
        {
            ShowTopic(null);
            return;
        }

        SelectTopic(previous is not null && topics.Contains(previous) ? previous : topics[0]);
    }

    private void SelectTopic(HelpTopic topic)
    {
        foreach (TreeViewItem category in TopicList.Items)
            foreach (TreeViewItem entry in category.Items)
                if (Equals(entry.Tag, topic))
                {
                    category.IsExpanded = true;
                    entry.IsSelected = true;
                    entry.BringIntoView();
                    ShowTopic(topic);
                    return;
                }
    }

    private void TopicList_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TreeViewItem { Tag: HelpTopic topic })
            ShowTopic(topic);
    }

    private void ShowTopic(HelpTopic? topic)
    {
        _selectedTopic = topic;
        TopicTitle.Text = topic?.Title ?? string.Empty;
        TopicSummary.Text = topic?.Summary ?? string.Empty;
        SectionList.ItemsSource = topic?.Sections;
        TopicScroll.ScrollToTop();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    internal static IReadOnlyList<HelpTopic> CreateTopics() =>
    [
        Topic("시작하기", "files", "시작하기와 문서 탭", "새 문서를 만들고 파일을 열어 여러 문서를 탭으로 편집합니다.", ["파일", "저장", "탭", "드롭"],
            Section("문서 열기", "파일 메뉴나 상단 열기 버튼을 사용합니다.\n\n전에 열었던 파일은 파일 → 최근 파일에서 다시 엽니다.\n\n탐색기에서 파일 하나 또는 여러 개를 일반 편집기 창으로 끌어 놓아도 각 파일이 별도 문서 탭으로 열립니다.\n\nWindows의 연결 프로그램으로 OmniEdit.exe를 선택하면 기존 OmniEdit 창으로 파일을 전달합니다. CSV·CFG 등을 빠르게 연속 실행해도 첫 창의 준비나 파일 읽기를 기다리지 않고 요청을 접수하며 실행 순서대로 탭에 추가합니다.\n\n이미 열린 파일은 해당 탭을 선택하고 최소화된 창은 복원합니다. 저장 등 일시적으로 바쁘면 접수한 요청을 보관했다가 이어서 엽니다.\n\n실행 중인 창이 없으면 새 창에 엽니다.\n\n새 문서나 파일 열기가 끝나면 바로 입력할 수 있습니다.\n\n여러 파일은 마지막 문서에 입력하며 로딩 중 다른 입력칸으로 이동했다면 포커스를 빼앗지 않습니다.", "Ctrl+N  새 문서\nCtrl+O  파일 열기\nCtrl+S  저장\nCtrl+Shift+S  다른 이름으로 저장"),
            Section("탭 관리", "탭의 점 표시는 저장하지 않은 변경이 있다는 뜻입니다.\n\n탭 제목을 같은 패널의 다른 탭 앞뒤로 끌어 놓으면 순서를 바꿀 수 있습니다.\n\n보기 → 문서 좌우 분할 또는 탭 우클릭 → 다른 쪽으로 이동으로도 분할할 수 있습니다.\n\n탭 제목을 편집 영역 오른쪽 끝으로 드래그하면 분할 미리보기가 나타납니다.\n\n놓으면 오른쪽에 분할하고, 분할 후에는 탭 제목을 양쪽 편집 영역 사이로 드래그해 이동합니다.\n\n탭을 OmniEdit 창 바깥에 놓으면 새 OmniEdit 창으로 분리됩니다. 미저장 내용·인코딩·선택·Undo를 유지하며 원래 창을 닫아도 새 창은 계속 사용할 수 있습니다.\n\n분리한 탭을 같은 프로세스의 다른 OmniEdit 창 탭바에 놓으면 그 위치에 합쳐집니다. 편집 영역에 놓으면 해당 패널 마지막에 추가됩니다.\n\nEsc로 드래그를 취소합니다.\n\n이동이나 닫기가 완료되어 한쪽이 비면 자동으로 분할을 해제하며 남은 문서의 편집 상태는 유지됩니다.\n\n탭을 우클릭하면 이 창을 제외하고 모두 닫기·모든 탭 닫기·경로 복사를 사용할 수 있습니다.\n\n수정한 탭을 닫을 때 저장 여부를 선택하며 취소하면 내용이 그대로 유지됩니다.", "Ctrl+W / Ctrl+F4  현재 탭 닫기\nCtrl+Shift+W  모든 문서 닫기\nCtrl+Tab  다음 탭\nCtrl+Shift+Tab  이전 탭")),

        Topic("시작하기", "large-files", "대용량 로그와 인코딩", "큰 로그도 빠르게 열고 원래 인코딩과 줄바꿈을 보존합니다.", ["대용량", "UTF-8", "UTF-16", "CP949", "CRLF", "LF"],
            Section("파일 형식 보존", "UTF-8, UTF-16 BOM과 한국어 Windows 인코딩을 감지합니다.\n\n저장할 때 기존 인코딩과 CRLF·LF·CR 줄바꿈을 유지하며 표현할 수 없는 문자가 있으면 UTF-8 저장을 안내합니다."),
            Section("인코딩 선택", "파일 → 인코딩 또는 하단 인코딩 표시에서 UTF-8(BOM 없음/있음), UTF-16 LE/BE(BOM), Windows-949를 선택합니다.\n\n저장 인코딩 변경은 현재 본문을 유지하고 다음 저장 형식을 바꾸며 탭에 미저장 변경으로 표시됩니다.\n\n이 인코딩으로 다시 열기는 디스크 파일을 다시 해석합니다.\n\n다시 열기에 실패하면 현재 내용을 유지하고 하단 상태바에 원인을 표시합니다.\n\n미저장 변경이 있으면 저장·버리기·취소를 선택하며, 선택한 인코딩으로 표현할 수 없는 문자는 저장을 차단합니다."),
            Section("자동 줄바꿈", "보기 → 자동 줄바꿈은 일반 문서의 긴 줄을 화면 폭에 맞춰 표시합니다.\n\n실제 개행과 Undo 기록은 바꾸지 않습니다.\n\n문서별로 선택하며 기본값은 OFF입니다.\n\n마지막 선택은 새 문서의 기본값으로 유지합니다.\n\nMerge에는 적용하지 않습니다."),
            Section("파일 변경 모니터링", "파일 메뉴의 ‘파일 변경 모니터링’이나 오른쪽 아래 ‘파일 감시’을 켜면 약 1초마다 파일 상태를 확인합니다.\n\n변경이 500ms 이상 안정되면 최신 내용을 불러올지 묻습니다. 비활성 문서는 선택할 때 확인합니다.\n\n저장하지 않은 본문·인코딩 변경이 있으면 버려진다는 경고를 표시하며 승인한 경우에만 교체합니다.\n\n같은 변경을 거절하면 다시 묻지 않습니다. 거절하거나 읽기에 실패한 뒤에는 파일 → 디스크에서 다시 불러오기로 재시도합니다.\n\n끄면 진행 중인 자동 확인도 취소합니다."),
            Section("큰 파일 사용", "파일을 여는 동안 상태바에서 진행 상황과 실제 로딩 시간을 확인할 수 있습니다.\n\n같은 문서가 수정되기 전에 만든 검색 결과는 검색 당시 본문을 공유합니다.\n\n수정 전후의 결과 탭을 오래 유지하면 각각의 스냅샷이 메모리에 남으므로 필요 없는 검색 결과 탭을 닫으세요."),
            Section("메모리와 처리 시간", "파일 전체를 편집 가능한 버퍼에 올리는 방식입니다.\n\n300MB 파일 20개는 원문만 약 6GB이며 검색 결과·Undo·Diff에는 추가 메모리가 필요합니다.\n\n열린 파일 전체 검색은 순차 계산하고 일치한 줄만 보관하며 중단할 수 있습니다.\n\n큰 문서의 정리는 백그라운드에서 계산하고 미리보기는 보이는 행부터 표시합니다.\n\n계산 중 원문 수정이나 탭 전환 시 정리 결과를 적용하지 않습니다.\n\n원문 캡처와 최종 적용 중에는 잠시 응답이 늦어질 수 있습니다.\n\n메모리가 부족하면 파일을 나누어 열거나 폴더 검색을 사용하세요.")),

        Topic("편집·표시", "highlights", "선택 표시와 하이라이트", "현재 줄, 잠시 선택한 텍스트, 계속 표시할 문구를 서로 다른 색으로 구분합니다.", ["하이라이트", "강조", "현재 줄", "선택", "색상", "더블클릭"],
            Section("현재 줄과 선택 영역", "커서가 있는 줄은 옅은 배경과 줄 번호로 표시합니다.\n\n드래그·더블클릭으로 선택한 부분은 더 선명한 배경으로 표시하며 다른 창으로 포커스를 옮겨도 선택 위치를 알아볼 수 있습니다.\n\n하단 줄·열 옆에 선택한 글자 수를 표시합니다.\n\nUTF-16 기준으로 계산하므로 이모지는 2자로 표시될 수 있고 줄바꿈도 포함됩니다."),
            Section("색으로 표시하기", "일반 편집기 또는 Merge에서 텍스트를 선택하고 우클릭의 하이라이트 메뉴를 엽니다.\n\n‘선택 영역만 표시’ 또는 ‘같은 문구 전체 표시’를 고른 뒤 노랑·주황·초록·파랑·보라·분홍이나 사용자 지정 색상을 선택합니다.\n\n전체 표시는 대소문자를 구분하는 문자 그대로의 일치입니다.", "ERROR를 선택 → 같은 문구 전체 표시 → 주황\nERROR만 표시되며 error는 포함되지 않습니다."),
            Section("수정과 표시 제거", "선택 영역 표시는 앞쪽에 글을 넣거나 지우면 위치를 따라가며 표시 내부를 수정하면 해제됩니다.\n\n같은 문구 전체 표시는 문서 수정 후 다시 찾습니다.\n\n겹친 곳은 마지막 표시가 우선합니다.\n\n‘해당 표시 제거’ 또는 ‘현재 편집 영역의 모든 표시 제거’로 정리하세요."),
            Section("보관 범위", "표시는 현재 문서 탭 또는 Merge 한쪽에만 속하며 닫으면 사라집니다.\n\n파일에 저장되지 않고 수정 상태나 텍스트 Undo에도 영향을 주지 않습니다.\n\n최근 선택한 색상은 다음 실행에 유지됩니다.\n\n큰 문서에서 같은 문구 전체 표시는 잠시 걸릴 수 있습니다.")),

        Topic("편집·표시", "zoom", "글자 크기와 줄 이동", "편집 화면에 맞춰 글자를 조절하고 원하는 줄로 바로 이동합니다.", ["글꼴", "크기", "확대", "축소", "Ctrl+G", "Ctrl+휠", "줌"],
            Section("크기 입력", "크기 목록에서 값을 고르거나 6~72pt 정수를 직접 입력합니다.\n\n범위를 벗어나거나 숫자가 아닌 값은 이전 크기로 되돌아가며 이유를 안내합니다.\n\n일반 편집기와 Merge는 크기를 따로 저장하고 Merge 좌우는 같은 크기를 사용합니다."),
            Section("확대와 초기화", "편집기에 포커스를 놓고 Ctrl+휠 또는 Ctrl++ / Ctrl+-로 1pt씩 바꿉니다.\n\nCtrl+0은 일반 편집기 15pt, Merge 11pt로 초기화합니다.\n\n도구의 입력칸에서는 그 입력칸의 기본 키 동작이 유지됩니다."),
            Section("줄 번호로 이동", "Ctrl+G를 누르고 1부터 현재 편집기의 전체 줄 수 사이 번호를 입력합니다.\n\nMerge에서는 포커스가 있는 쪽으로 이동합니다.\n\n범위를 벗어나면 입력창의 안내에 따라 값을 고쳐 입력하세요.", "Ctrl+G → 1500 → 확인\n현재 편집기의 1500번째 줄로 이동")),

        Topic("검색·결과", "search", "검색 조건과 최근 검색", "모두 포함·하나라도 포함·제외 조건을 조합해 필요한 줄을 찾습니다.", ["검색", "AND", "OR", "제외", "최근 검색"],
            Section("조건 입력", "쉼표로 단어를 나눕니다.\n\n‘모두 포함’의 단어는 전부 있어야 하고, ‘하나라도 포함’은 그중 하나가 있으면 됩니다.\n\n‘제외’ 단어가 있는 줄은 결과에서 빠집니다.", "모두 포함: AAA, BBB\n제외: CC\n→ AAA와 BBB가 모두 있고 CC는 없는 줄"),
            Section("일반 찾기와 조건", "‘찾을 텍스트’에 단어나 문장을 입력하세요. Enter로 다음 위치, Shift+Enter로 이전 위치를 찾습니다. 오른쪽 ×는 입력한 검색어만 지웁니다.\n\nF3/Shift+F3도 다음·이전 위치로 이동하며 결과 탭은 만들지 않습니다.\n\n‘모두 찾기’는 현재 문서의 일치 줄을 결과 탭에 모읍니다.\n\n‘포함·제외 조건 사용’을 켜면 세 조건칸을 조합해 줄을 찾습니다.\n\n쉼표로 단어를 나눕니다.", "일반 찾기: ERROR → 찾기\n조건 찾기: 모두 포함 AAA, BBB / 제외 CC → 모두 찾기"),
            Section("범위와 반복 검색", "‘열린 파일 모두’는 열린 모든 문서의 검색 당시 내용을 검색합니다.\n\n‘폴더 내 검색’을 켜고 ‘현재 문서 폴더’를 누르면 저장된 현재 문서의 폴더를 자동으로 설정합니다. 새 문서처럼 저장 경로가 없으면 버튼을 사용할 수 없습니다. 직접 고르려면 ‘폴더 선택…’을 사용하세요.\n\n하위 폴더와 파일 형식을 정하고 ‘폴더 모두 찾기’를 누르세요. 프로그램을 다시 실행하면 검색 폴더를 새로 선택합니다.\n\n‘찾기’와 찾을 텍스트 입력칸의 Enter는 폴더 검색을 켜도 현재 문서에서만 찾습니다.\n\n포함·제외 조건을 사용하면 일반 찾을 텍스트는 비활성화되고 세 조건칸으로 검색합니다.\n\n결과에는 파일과 원본 줄 번호가 표시됩니다.\n\n편집기에서 한 줄 문구를 선택하고 Ctrl+F를 누르면 일반 찾기에 바로 채웁니다.\n\n선택이 없거나 검색 입력칸에 포커스가 있으면 Ctrl+F는 마지막 검색칸의 내용을 전체 선택해 새 입력으로 교체하며, 패널을 닫았다면 다시 엽니다.\n\n‘조건 초기화’는 세 조건칸만 비웁니다.", "Ctrl+F  검색칸 전체 선택\nCtrl+H  선택 문구를 치환 원문칸에 채우고 전체 선택 (선택이 없으면 기존 값 유지)\nEsc  오른쪽 패널 숨기기"),
            Section("검색 옵션", "검색 방식에서 대소문자 구분과 완전한 단어를 설정합니다.\n\n결과 표시를 펼치면 ‘주변 줄 함께 보기’를 설정할 수 있습니다. 0은 일치 줄만 표시하고, 2는 앞뒤 2줄도 함께 표시합니다. 현재 문서·폴더 검색에 적용되며 열린 파일 전체 검색에는 적용되지 않습니다. 주변 줄을 설정하면 ‘결과 표시’를 접어도 앞뒤 몇 줄을 표시하는지 확인할 수 있습니다.\n\n최근 검색은 조건과 옵션을 최신 20개까지 저장합니다.\n\n펼친 메뉴·콤보와 한글 조합 중 Esc는 해당 입력 컨트롤의 처리를 먼저 따릅니다.", "F3 / Shift+F3  다음 / 이전 일치 위치")),

        Topic("검색·결과", "search-results", "검색 결과 탭", "검색할 때마다 독립된 결과 탭이 생기며 이전 검색 결과도 계속 사용할 수 있습니다.", ["결과", "복사", "추출", "삭제", "스냅샷"],
            Section("결과 탐색과 복사", "파일 이름·원본 줄 번호·내용이 표시됩니다. 파일 이름에 마우스를 올리면 전체 경로가 보입니다. ●는 일치한 줄이고 ↳는 주변 줄입니다.\n\n결과 행은 일반 편집기에서 선택한 글꼴과 크기(6~72pt)를 사용합니다.\n\n글꼴을 바꾸면 이미 열린 결과와 별도 결과 창에도 즉시 반영되며 버튼·탭 제목은 바뀌지 않습니다.\n\n행을 한 번 클릭하거나 Enter를 누르면 해당 원본 줄로 이동하며 결과 목록에서 계속 선택할 수 있습니다.\n\nCtrl·Shift로 여러 행을 선택할 수 있습니다.\n\n전체 복사는 일치 행만 원본 순서로 포함하며 ‘복사 시 줄 번호 포함’은 기본 OFF입니다.\n\n결과 목록에 포커스가 있을 때 Ctrl+W로 현재 결과 탭을 닫습니다.\n\n결과 탭을 우클릭하면 개별·다른·모든 결과를 닫거나 검색 조건을 복사할 수 있습니다.", "Ctrl+C  선택 결과 복사\n줄 번호 포함 시: 123: 원문"),
            Section("접기와 별도 창", "상단 명령은 한 줄이며 ‘더 보기’에서 복사 시 줄 번호 포함을 설정합니다.\n\n‘—’를 누르면 아래 복원 바만 남기고 접습니다.\n\n‘↗’로 결과를 별도 창에 옮길 수 있고 ‘↙’ 또는 별도 창 닫기로 본창에 다시 붙입니다.\n\n선택한 행과 결과 탭은 유지되며 두 위치 모두 Ctrl+C로 선택 행을 복사합니다.\n\n선택이 없으면 클립보드를 바꾸지 않습니다.\n\n새 검색은 접힌 결과를 펼칩니다."),
            Section("추출과 삭제", "‘전체 새 문서’ 또는 ‘선택 새 문서’는 검색 당시 본문만 새 탭에 복사합니다.\n\n화면의 줄 번호는 추가하지 않으며 본문의 숫자와 원본 문서는 그대로 유지합니다.\n\n원문이 수정되거나 닫힌 뒤에도 복사·새 문서 추출은 가능하지만 원문 이동과 삭제는 차단됩니다.")),

        Topic("텍스트 정리", "trim", "기준 앞뒤·사이 삭제", "각 줄에서 기준 문자열의 앞·뒤 또는 두 기준 사이를 처리합니다.", ["머리", "꼬리", "사이", "기준"],
            Section("기준 앞뒤 텍스트 삭제", "‘기준 앞 텍스트 삭제’는 각 줄의 첫 기준 앞을, ‘기준 뒤 텍스트 삭제’는 첫 기준 뒤를 지웁니다.\n\n기준 문자열 자체는 ‘시작 기준 유지’로 남기거나 삭제할 수 있습니다. 기준이 없는 줄은 그대로 유지합니다.", "원문: INFO | 실제 내용\n기준 |, 시작 기준 유지 켬\n기준 앞 텍스트 삭제 → | 실제 내용"),
            Section("두 기준 사이", "‘두 기준 사이 삭제’는 첫 시작 기준과 그 뒤 첫 종료 기준 사이를 지웁니다. ‘두 기준 사이만 남기기’는 해당 내용만 남깁니다.\n\n시작·종료 기준의 유지 여부를 각각 정할 수 있습니다. 두 기준이 순서대로 없는 줄은 그대로 유지하며, 여러 쌍이나 중첩 구조 전체를 처리하지는 않습니다.")),

        Topic("텍스트 정리", "line-tools", "줄 꾸미기·분할·합치기", "반복되는 줄 단위 작업을 미리보기와 한 번의 Undo로 처리합니다.", ["글자 삭제", "접두사", "접미사", "분할", "합치기", "줄 번호"],
            Section("왼쪽·오른쪽 글자 수만큼 삭제", "각 줄의 왼쪽 또는 오른쪽에서 지정한 글자 수를 삭제합니다. 이모지와 결합 문자는 중간에서 자르지 않습니다.\n\n0이면 그대로이며, 줄보다 많은 글자 수를 입력하면 그 줄은 빈 줄이 됩니다. 음수는 입력할 수 없습니다."),
            Section("각 줄 앞·뒤에 텍스트 추가", "입력한 문구를 각 줄 앞이나 뒤에 그대로 붙입니다.\n\n‘빈 줄에도 적용’을 끄면 내용이 없거나 공백·탭만 있는 줄은 건너뜁니다. 반복 적용하면 같은 문구가 다시 추가됩니다."),
            Section("구분자로 줄 나누기", "입력한 구분자를 모두 줄바꿈으로 바꿉니다. 연속 구분자는 빈 줄을 만들고, 각 항목의 공백은 유지합니다. 구분자는 비울 수 없습니다.\n\nCSV의 따옴표나 이스케이프는 해석하지 않습니다.", "구분자 ,\na,, b, → a ↵ 빈 줄 ↵  b ↵\n↵는 줄바꿈 표시"),
            Section("여러 줄을 한 줄로 합치기", "문서의 줄바꿈을 입력한 구분자로 바꿉니다. 구분자를 비우면 줄을 바로 이어 붙입니다.\n\n빈 줄과 마지막 개행도 구분자로 바뀌므로 구분자가 연속되거나 끝에 붙을 수 있습니다.", "구분자 ,\na ↵ 빈 줄 ↵ b ↵ → a,,b,"),
            Section("줄 번호 추가·제거", "‘줄 번호 추가’는 시작 번호부터 연속된 번호와 구분자를 각 줄 앞에 붙입니다. 빈 줄을 제외하면 공백·탭만 있는 줄은 건너뛰며 번호도 사용하지 않습니다.\n\n‘줄 번호 제거’는 줄 앞의 숫자와 구분자 형식이 맞는 부분을 지웁니다. 이 도구가 붙였는지는 구별하지 않으므로 원래 본문의 번호도 제거될 수 있습니다.", "구분자 : (뒤 공백 포함)\n2026: 원문 → 원문")),

        Topic("텍스트 정리", "cleanup", "포함 줄 삭제와 빠른 정리", "줄 삭제, 치환과 공백 정리를 제공합니다.", ["행 삭제", "줄 삭제", "치환", "중복", "공백"],
            Section("특정 텍스트 포함 줄 삭제", "입력한 텍스트가 포함된 줄을 통째로 삭제합니다. 부분 일치와 대소문자 구분 옵션을 지원합니다.\n\n일치하는 문자열만 지우려면 ‘일괄 치환’의 바꿀 텍스트를 비워 두세요."),
            Section("일괄 치환", "각 줄에서 찾을 텍스트와 일치하는 부분을 모두 바꿉니다. 대소문자는 구분하지 않으며 정규식이나 줄을 걸친 찾기는 지원하지 않습니다.\n\n찾을 텍스트는 비울 수 없습니다. 바꿀 텍스트를 비우면 일치 부분만 삭제합니다."),
            Section("빠른 정리", "중복 줄 제거는 대소문자를 구분하지 않고 첫 줄만 남깁니다. 앞뒤 공백은 비교에 포함됩니다.\n\n빈 줄 제거는 공백·탭만 있는 줄까지 모두 삭제합니다. 연속 빈 줄 줄이기는 빈 줄을 한 줄씩 남겨 문단 간격을 유지합니다.\n\n줄 앞뒤 공백 제거는 각 줄의 들여쓰기와 끝 공백을 제거하며 줄 안쪽 공백은 유지합니다. 코드의 들여쓰기도 삭제되므로 미리보기를 확인하세요.")),

        Topic("텍스트 정리", "preview", "미리보기·바로 적용·Undo", "대량 변경은 먼저 확인하거나 즉시 적용할 수 있습니다.", ["미리보기", "적용", "Undo", "Redo"],
            Section("적용 범위와 설명", "텍스트 정리는 현재 문서 전체에 적용합니다. 선택 영역만 처리하지는 않습니다.\n\n줄 단위 편집의 기능 선택 상자와 기능 제목에 마우스를 올리면 설명과 예시가 표시됩니다.\n\n미리보기 후 적용하거나 바로 적용할 수 있습니다. Ctrl+Z로 되돌립니다."),
            Section("안전하게 확인하기", "미리보기는 줄별 변경 전후와 변경·건너뜀 통계를 보여줍니다.\n\n변경할 항목이 없거나 원문이 수정되어 미리보기가 만료되면 ‘변경 적용’ 버튼은 비활성화됩니다."),
            Section("바로 적용", "‘바로 적용’은 별도 확인창 없이 현재 문서에 적용합니다.\n\n미리보기 적용과 바로 적용은 Ctrl+Z 또는 상단·정리 패널·미리보기의 ‘실행 취소’ 한 번으로 전체를 되돌립니다.\n\n이후 직접 편집했다면 그 편집부터 역순으로 취소합니다.\n\n되돌릴 내용이 없으면 버튼은 비활성화됩니다.", "Ctrl+Z  실행 취소\nCtrl+Y  다시 실행")),

        Topic("설정·단축키·문제 해결", "settings", "즐겨찾기·글꼴·테마·설정", "자주 쓰는 도구와 화면 설정은 다음 실행에도 유지됩니다.", ["즐겨찾기", "폰트", "맑은 고딕", "다크", "설정"],
            Section("즐겨찾기", "별표 메뉴나 ‘도구 → 즐겨찾기 편집’에서 자주 쓰는 정리 기능을 고정하거나 해제합니다.\n\n공간이 부족한 즐겨찾기는 별표 메뉴에서 사용할 수 있습니다.\n\n오른쪽 위 ‘Aa’ 또는 ‘보기 → 글꼴 및 크기…’에서 글꼴과 크기를 변경합니다.\n\n입력이 필요한 도구는 버튼을 누르면 해당 항목을 열고, 즉시 실행형 기능은 미리보기를 만듭니다."),
            Section("글꼴과 테마", "설치된 Windows 글꼴을 검색해 선택할 수 있으며 맑은 고딕은 ‘맑은 고딕 (Malgun Gothic)’으로 표시됩니다.\n\n기본 라이트·다크, VS Code Dark+, One Dark, Solarized Light 중 색감을 고를 수 있습니다.\n\n현재 선택은 메뉴에 표시되고 열린 편집기·Merge·매크로·도움말의 배경과 메뉴에도 적용됩니다.\n\n각 도구 창은 자신을 연 메인 창의 테마를 따릅니다. 매크로 변경 전후 미리보기는 메인 창의 본문 글꼴과 크기를 따르며, Merge 글자 크기는 별도로 유지됩니다.\n\n파일·저장·색상 대화상자는 Windows 스타일을 따릅니다."),
            Section("검색·정리 창", "제목의 겹친 창 아이콘으로 검색·정리를 별도 창에 엽니다.\n\nX와 Esc는 창을 숨기며 입력값·선택 탭·스크롤을 유지합니다.\n\nCtrl+F/H, 검색·정리 토글, 즐겨찾기로 같은 창을 다시 엽니다.\n\n우측 패널로 되돌리려면 패널 복귀 아이콘을 누르세요.\n\n재실행 시에는 본창에 붙은 상태로 시작합니다.\n\n별도 창의 대상은 메인 창에서 선택한 문서입니다."),
            Section("화면과 자동 저장", "테마·글꼴·일반 및 Merge 크기·최근 하이라이트 색상·패널 상태·최근 검색·도구 입력값은 변경 후 자동 저장됩니다.\n\n저장 실패는 상태바에 원인이 표시됩니다.\n\n미저장 일반 문서는 10초마다 자동 복구본을 별도로 보관합니다. 비정상 종료 뒤 다시 실행하면 복구를 제안하며 미저장 탭으로 엽니다. 복구본은 원본 파일을 덮어쓰지 않습니다.\n\n저장 또는 명시적인 변경 버리기 후 복구본을 정리합니다. 저장 도중 계속 편집하거나 복구 쓰기가 실패한 경우 마지막 정상 복구본 이후 내용은 복구되지 않을 수 있습니다.\n\nUndo 기록, 검색 결과 탭, Merge 탭과 하이라이트 자체는 재실행 후 복원하지 않습니다."),
            Section("여러 프로그램 동시 실행", "파일 없이 OmniEdit 아이콘을 실행하면 같은 프로세스에 새 창을 추가로 엽니다.\n\n파일 더블클릭은 먼저 실행한 창으로 전달하고, 그 창을 닫으면 남은 창이 수신합니다.\n\n종료·저장 확인 중에는 요청이 거절되므로 확인을 마친 뒤 다시 열어 주세요.\n\n업그레이드한 직후에는 기존 실행본을 모두 종료하고 새 버전을 실행하세요.\n\n각 창의 문서와 검색 결과는 따로 유지합니다. 문서 탭을 다른 창의 탭바나 편집 영역으로 드래그하면 내용, 선택, 인코딩과 실행 취소 기록을 유지하여 이동합니다. 이전 버전의 별도 프로세스 사이 이동은 지원하지 않습니다.\n\n설정과 저장한 매크로는 공유하며 설정은 마지막에 저장한 값이 적용됩니다.")),

        Topic("비교·병합", "diff", "Diff 작업 공간과 Merge 탭", "여러 비교 작업을 전용 창의 탭으로 동시에 열어 둡니다.", ["Diff", "Merge", "비교", "병합", "탭"],
            Section("메인 편집기를 닫은 뒤", "메인 편집기를 닫아도 비교/병합 창은 계속 사용할 수 있습니다. 숨겨 둔 창도 다시 표시됩니다. 본문·선택·실행 취소 기록을 유지하며 편집·비교·저장을 계속할 수 있습니다.\n\n닫힌 원본 탭과의 연결은 해제됩니다. 파일 경로가 있으면 해당 파일에 저장하고, 경로가 없으면 저장 위치를 선택합니다. 저장되지 않은 원본의 비교 내용도 저장 대상에 포함합니다.\n\n새 문서 추출은 새 편집기 창을 엽니다. 마지막 작업 창을 닫으면 프로그램이 종료됩니다."),
            Section("작업 공간 열기", "‘도구 → 비교/병합 창 열기’ 또는 상단의 비교/병합 버튼을 누르면 좌우가 비어 있는 Diff 작업 공간이 바로 열립니다.\n\n빈 영역에 곧바로 입력하거나 소스를 선택할 수 있습니다.\n\n+ 버튼으로 Merge 탭을 추가하며 각 탭은 텍스트, Undo, 옵션, 스크롤과 현재 차이를 독립적으로 유지합니다.\n\nEsc로 작업 공간을 닫을 수 있습니다."),
            Section("검색·치환과 가로 이동", "찾기·바꾸기 버튼 또는 Ctrl+F/H로 검색 막대를 엽니다. 왼쪽·오른쪽 대상과 대소문자·완전한 단어 옵션을 선택합니다. F3/Shift+F3으로 다음·이전 일치를 찾고 Esc는 검색 막대를 먼저 닫습니다.\n\n찾기 입력란의 Enter/Shift+Enter는 다음/이전 찾기입니다. 바꿀 텍스트 입력란의 Enter는 현재 일치 항목을 바꾸고 Shift+Enter는 이전 항목을 찾습니다. 선택된 항목이 없으면 먼저 다음 일치를 선택합니다.\n\n편집 잠금 상태에서는 치환할 수 없습니다. 모두 바꾸기는 Ctrl+Z 한 번으로 되돌립니다. 긴 줄은 아래 가로 스크롤로 이동합니다.\n\nCtrl+Shift+S는 다른 이름으로 저장합니다. 열린 메모 문서와 연결된 쪽은 원본 연결과 미반영 상태를 유지하면서 사본을 저장합니다."),
            Section("Merge 탭", "탭 제목에는 좌우 이름과 차이 개수가 표시되고 수정된 탭에는 점이 붙습니다.\n\n탭바의 +로 비교를 추가하고 작업 공간 메뉴에서 글자 크기·다른/모든 비교 닫기·도움말을 사용합니다.\n\n탭을 우클릭하면 해당·다른·모든 비교 닫기 메뉴가 나옵니다.\n\n탭을 닫을 때 수정한 내용의 저장·원본 반영·추출·버리기 여부를 선택합니다.", "Ctrl+W  현재 Merge 탭 닫기\nCtrl+Tab / Ctrl+Shift+Tab  Merge 탭 순환")),

        Topic("비교·병합", "diff-folders", "폴더 비교", "좌우 폴더 목록을 같은 행으로 대응시키고 새 탭에서 파일 비교를 엽니다.", ["폴더", "경로", "하위 폴더", "바이너리", "새로고침"],
            Section("파일·폴더 공통 화면", "상단에 좌우 경로를 입력하고 아래에서 내용을 비교합니다. 파일 비교에서는 경로 입력 후 Enter로 해당 파일을 불러옵니다.\n\n폴더 목록은 현재 위치의 같은 이름을 같은 행에 놓으며, 한쪽 전용 항목의 반대쪽은 빈칸입니다. 가운데 기호는 = 동일, ≠ 변경, ← 왼쪽 전용, → 오른쪽 전용, ! 오류, ▸ 폴더(내부 미비교)입니다. 양쪽 선택과 세로 스크롤은 함께 움직입니다."),
            Section("폴더 비교 시작", "비교/병합 창의 작업 공간 → 새 폴더 비교를 선택합니다. 왼쪽과 오른쪽 폴더 경로를 입력하거나 선택하고 비교 / 새로고침을 누릅니다.\n\n현재 폴더 바로 아래 파일과 폴더만 나열하고 파일은 실제 바이트로 비교합니다. 하위 폴더 내부는 미리 탐색하지 않으며, 더블클릭이나 Enter로 열면 새 폴더 비교 탭에서 비교합니다. 기존 탭의 경로·목록·선택·스크롤은 유지됩니다. 상위 탭 버튼이나 원래 탭을 눌러 돌아갈 수 있으며, 상위 탭을 닫아도 하위 비교는 유지됩니다. 한쪽 전용 폴더도 반대쪽을 비어 있는 위치로 간주해 열 수 있으며, 파일 저장 전에는 폴더를 생성하지 않습니다.\n\n양쪽에 폴더가 있어도 내부가 같다고 판정하지 않습니다. 차이만 보기에서도 폴더는 표시합니다. 공백·대소문자 무시 옵션은 파일 바이트 판정에 적용하지 않습니다. 링크·정션, 접근 실패, 파일/폴더 충돌은 오류로 표시합니다."),
            Section("파일 상세 비교와 갱신", "동일·내용 다름·왼쪽에만 있음·오른쪽에만 있음·오류를 표시합니다. 차이만 보기를 켜면 동일 파일을 숨깁니다. 오류 원인은 행의 도움말에서 확인합니다.\n\n파일 행을 더블클릭하거나 Enter를 누르면 새 파일 비교 탭을 엽니다. 원래 폴더 탭의 목록과 위치는 유지합니다. 한쪽 전용 파일은 반대쪽을 빈 내용으로 열며 저장할 때만 파일과 필요한 폴더를 생성합니다. 바이너리는 텍스트 비교로 열 수 없습니다.\n\n폴더 탭으로 돌아오면 열었던 파일을 다시 비교합니다. 파일 추가·삭제를 포함한 전체 갱신은 F5입니다. 비교 중에는 취소할 수 있습니다.")),

        Topic("비교·병합", "diff-sources", "Diff 파일 드롭과 소스", "파일을 좌우에 놓거나 두 파일을 한 번에 놓아 즉시 비교합니다.", ["드래그", "드롭", "파일 두 개", "클립보드"],
            Section("파일 놓기", "파일 하나를 원하는 좌우 영역에 놓으면 그쪽 소스로 설정됩니다.\n\n파일 두 개를 작업 공간에 함께 놓으면 새 Merge 탭의 왼쪽과 오른쪽에 OS 전달 순서대로 배치합니다.\n\n완전히 빈 탭이 있으면 그 탭을 재사용합니다."),
            Section("다른 소스", "각 영역의 소스 메뉴에서 파일, 열린 문서, 클립보드를 선택하거나 비울 수 있습니다.\n\n열린 문서와 클립보드는 좌우 소스 메뉴에서 선택합니다.\n\n폴더는 열지 않으며 세 개 이상을 놓으면 앞의 두 파일만 사용합니다.")),

        Topic("비교·병합", "diff-navigation", "차이 탐색과 병합", "변경 블록을 이동하고 필요한 방향으로 복사합니다.", ["추가", "삭제", "수정", "스크롤 동기화", "블록 복사"],
            Section("차이 보기", "추가·삭제·수정 줄은 색과 여백 표시로 구분됩니다.\n\n줄 단위 결과를 먼저 보여주고 화면에 보이는 줄의 내부 차이를 계산합니다.\n\n아주 긴 줄은 줄 전체 강조만 표시합니다.\n\n이전·다음 버튼으로 블록을 이동하며 스크롤 동기화를 켜면 대응되는 좌우 줄이 함께 보입니다.\n\n오른쪽 차이 지도에는 변경 위치와 현재 화면 범위가 표시됩니다.\n\n지도를 클릭하면 가까운 차이로 이동합니다.", "F7 / F8  이전 / 다음 차이\nAlt+↑ / Alt+↓도 사용 가능"),
            Section("비교 결과 갱신", "파일을 열거나 내용을 편집하고 비교 옵션을 바꾸면 현재 탭의 차이가 자동으로 갱신됩니다.\n\n입력 중에는 계산을 잠시 미루며, 내용이 다시 바뀌거나 다른 탭으로 이동하면 이전 계산을 취소합니다.\n\n오래된 결과로는 병합할 수 없습니다.\n\n필요할 때 F5로 현재 탭을 다시 비교할 수 있습니다.", "F5  현재 탭 다시 비교"),
            Section("비교 옵션", "한 줄 명령바의 옵션 메뉴에서 공백·대소문자·빈 줄 무시, 세로·가로 스크롤 동기화, 병합 후 다음 차이를 설정합니다.\n\n공백 무시는 앞뒤 공백과 연속 공백·탭 차이를, 대소문자 무시는 영문 대소문자 차이를, 빈 줄 무시는 공백만 있는 줄을 비교에서 제외합니다.\n\n옵션은 비교할 기준만 바꾸며 병합에는 원문을 사용합니다.\n\nCRLF·LF·CR 형식 차이는 무시하지만 파일 끝 개행 유무는 별도 차이로 표시합니다.\n\n가로 동기화는 기본 OFF이며 세로와 독립적으로 저장합니다. 각각 끄면 해당 방향으로 양쪽을 따로 스크롤할 수 있습니다.\n\n병합은 현재 화면 위치를 유지합니다. 병합 후 다음 차이를 켰을 때만 다음 차이로 이동합니다.\n\n차이 개수는 명령바에, 통계와 현재 차이 범위는 하단에 표시합니다.\n\n탭 우측의 작은 색상 범례에서 추가·삭제·변경을 확인합니다."),
            Section("병합과 복사", "가운데 벡터 화살표로 해당 블록을 반대쪽에 복사합니다.\n\n화살표가 겹치면 현재 차이를 우선 표시하므로 다른 차이는 F7/F8로 선택하세요.\n\n전체 방향 복사는 상단 복사 메뉴에 있습니다. 한쪽만 채운 비교에서도 비어 있는 반대쪽으로 전체 복사할 수 있습니다. 같은 내용의 전체 복사는 수정 표시나 Undo 항목을 추가하지 않습니다.\n\n제목 옆 잠금 아이콘을 켜면 그쪽 내용의 편집과 병합 덮어쓰기를 막습니다.\n\n블록·전체 병합은 각각 한 번의 Undo로 복원됩니다.\n\n병합 후 다음 차이를 켜면 단일 블록 병합 뒤 이후 차이로 이동하며 마지막에서는 순환하지 않습니다.\n\n이 옵션은 기본 OFF이며 전체 복사에는 적용하지 않습니다.", "Alt+←  오른쪽 블록을 왼쪽으로\nAlt+→  왼쪽 블록을 오른쪽으로"),
            Section("차이 복사", "상단 복사 → 현재 차이 복사에서 왼쪽·오른쪽·양쪽을 선택합니다.")),

        Topic("비교·병합", "diff-save", "Diff 저장과 원본 반영", "Diff 편집 내용과 실제 문서·디스크 저장은 명시적으로 구분됩니다.", ["원본 반영", "stale", "외부 변경", "저장"],
            Section("열린 문서에 반영", "열린 문서에서 복사한 Diff 버퍼를 편집해도 원본 탭은 즉시 바뀌지 않습니다.\n\n‘원본 탭에 반영’을 눌러 전체를 한 번의 Replace 작업으로 적용하며 디스크에는 아직 저장하지 않습니다."),
            Section("변경 충돌 보호", "연결된 원본 문서나 직접 연 파일이 변경되면 활성 비교 탭에서 새 버전마다 한 번 최신 내용을 불러올지 확인합니다.\n\n미저장 수정이 있으면 버려진다는 경고를 함께 표시합니다. 거절하거나 읽기에 실패하면 현재 비교 내용을 유지하며, 변경 안내의 원본 다시 불러오기로 재시도할 수 있습니다.\n\n자물쇠는 직접 편집과 병합 덮어쓰기를 막습니다. 승인한 원본 다시 불러오기는 잠금을 유지한 채 반영합니다.\n\n연결된 문서가 변경된 상태에서 일반 원본 반영은 차단됩니다. 손실 가능성을 확인한 뒤 현재 Diff 내용으로 원본을 교체할 수 있습니다.\n\n직접 연 파일도 길이와 수정 시각이 달라지면 덮어쓰기 전에 경고합니다."),
            Section("닫기와 저장", "병합만으로 디스크 파일이 자동 저장되지는 않습니다.\n\nCtrl+S는 포커스가 있는 쪽을 저장합니다.\n\n클립보드 소스는 다른 이름으로 저장하거나 새 문서로 추출할 수 있습니다.\n\n종료에서 취소하면 작업 공간과 일반 문서가 모두 유지됩니다.")),

        Topic("설정·단축키·문제 해결", "shortcuts", "키보드 단축키", "편집기와 Diff 작업 공간에서 자주 쓰는 명령을 키보드로 실행합니다.", ["키보드", "단축키", "F1"],
            Section("파일과 탭", "Ctrl+N 새 문서\nCtrl+O 열기\nCtrl+S 저장\nCtrl+Shift+S 다른 이름으로 저장\nCtrl+W/Ctrl+F4 현재 탭 닫기\nCtrl+Shift+W 모두 닫기\nCtrl+Tab/Shift+Ctrl+Tab 탭 순환"),
            Section("편집과 검색", "Ctrl+Z/Y 실행 취소·다시 실행\nCtrl+X/C/V 잘라내기·복사·붙여넣기\nCtrl+A 전체 선택\nCtrl+F 검색\nCtrl+H 치환\nF3/Shift+F3 다음·이전 결과\nF1 도움말\nCtrl+PageDown/PageUp 다음·이전 문서 탭"),
            Section("화면과 도움말", "Ctrl+휠 또는 Ctrl++/- 글자 크기 조절\nCtrl+0 기본 크기로 복원(일반 15pt, Merge 11pt)\nCtrl+G 줄 이동\n도움말 창의 Ctrl+F 검색\n도움말 목차의 방향키로 주제 이동 및 섹션 펼치기·접기\n도움말 검색칸에서 Esc 검색어 지우기"),
            Section("Diff / Merge", "F5 다시 비교\nF7/F8 또는 Alt+↑/↓ 이전·다음 차이\nAlt+← 오른쪽에서 왼쪽 병합\nAlt+→ 왼쪽에서 오른쪽 병합\nCtrl+S 포커스 쪽 저장\nCtrl+W 현재 Merge 탭 닫기")),

        Topic("매크로", "macros", "작업 매크로", "검색·치환·삭제·정리를 원하는 순서로 조립해 저장하고 다시 실행합니다.", ["매크로", "자동화", "단계", "JSON", "반복 작업"],
            Section("단계 조립", "‘도구 → 매크로 창 열기’ 또는 상단의 매크로 버튼을 눌러 이름을 정하고 단계를 추가합니다.\n\n검색도 자유롭게 배치하는 동작 중 하나입니다.\n\n단계마다 전체 문서 또는 최근 검색에서 찾은 줄을 대상으로 지정하고 순서를 이동하거나 일시 비활성화할 수 있습니다.\n\nEsc로 매크로 창을 닫을 수 있으며 수정한 매크로는 저장 여부를 확인합니다.", "AAA와 BBB 검색 → 찾은 줄에서 [DEBUG] 치환 → 빈 줄 정리"),
            Section("찾은 줄 추적", "검색 후 줄 내용이 바뀌어도 찾았던 줄을 계속 처리합니다.\n\n다시 검색하면 대상이 바뀝니다.\n\n분할된 줄은 원래 대상 여부를 이어받고, 찾은 줄 합치기는 서로 연속된 구간만 합칩니다.\n\n대상 줄 삭제와 대상 줄만 남기기는 서로 다른 동작입니다.\n\n찾은 줄이 0개면 해당 대상 단계는 건너뛰며 전체 문서 단계는 계속 실행됩니다."),
            Section("실행과 저장", "미리보기로 단계별 통계와 변경 전후를 확인하거나 바로 실행할 수 있습니다.\n\n전체 실행은 Ctrl+Z 또는 ‘편집 실행 취소’ 한 번으로 복원합니다.\n\n표시된 대상 문서를 확인하세요.\n\n이후 직접 편집했다면 그 편집부터 취소합니다.\n\n‘실행 중단’은 계산만 중단하는 별도 기능입니다.\n\n중단·오류·실행 중 원문 변경 시 결과를 적용하지 않습니다.\n\nCtrl+S는 현재 매크로를 저장합니다. 매크로 창의 위치와 크기는 다시 열 때 복원됩니다.\n\n매크로 저장은 문서 저장과 별개이며 JSON 내보내기·가져오기로 다른 PC에 옮길 수 있습니다.\n\n파일 일괄 처리와 키 입력 기록은 지원하지 않습니다.")),

        Topic("설정·단축키·문제 해결", "limitations", "알려진 제약", "현재 지원 범위와 사용 시 주의할 점을 안내합니다.", ["제약", "정규식", "3-way", "플러그인"],
            Section("일반 편집기", "초대용량 로그 스트리밍 전용 모드, 정규식 직접 입력, 코드 구문 강조, 플러그인과 클라우드 동기화는 현재 제공하지 않습니다."),
            Section("Diff / Merge", "동일 영역 접기, 문자열 일부만 반영하는 Smart Merge, Merge Basket, Bookmark·Memo, 사용자 지정 Ignore Regex, Snapshot·Timeline과 실제 3-way Merge는 후속 범위입니다."))
    ];

    private static HelpTopic Topic(string category, string id, string title, string summary, IReadOnlyList<string> keywords, params HelpSection[] sections) =>
        new(title, summary, keywords, sections) { Category = category, Id = id };

    private static HelpSection Section(string heading, string body, string? example = null) => new(heading, body, example);
}
