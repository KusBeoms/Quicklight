// README 용 GIF 만들기: dotnet run --project tools\Showcase -- <출력 폴더> [장면...], GIF 만들기는 src/spec.md 의 "README 화면"
// 런처 창을 화면 밖에 띄워 창 내용만 그려 저장한다. 바탕 화면, 내 파일, 열린 창, 클립보드, 대화 기록은 읽거나 쓰지 않는다.
// 단축키, 트레이, 자동 실행, 설정 저장이 없어 실행 중인 Quicklight 에 영향이 없다.
// translate, qutra 장면은 설치된 로컬 모델을 띄운다 (OpenRouter 는 쓰지 않음).
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Quicklight;
using Quicklight.Core;
using Quicklight.Core.Ai;
using Quicklight.Core.Currency;
using Quicklight.Core.Providers;
using Quicklight.Siri;

const int Width = 988, Fps = 12;
const string Demo = @"C:\QuicklightDemo"; // 미리보기 장면의 예제 파일. 이 프로그램이 만들고 지운다.
const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "showcase");
var only = args.Skip(1).ToHashSet();
var error = Path.Combine(outDir, "error.txt");
Directory.CreateDirectory(outDir);
File.Delete(error);

var thread = new Thread(() =>
{
    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
    const string pack = "pack://application:,,,/Quicklight;component/";
    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(pack + "Siri/Styles.xaml") });
    app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    app.Resources["UiFont"] = new FontFamily(new Uri(pack), "./Assets/Fonts/#The Jamsil 3 Regular, Segoe UI Variable Text, Segoe UI, Malgun Gothic");
    app.Resources["UiFontBold"] = new FontFamily(new Uri(pack), "./Assets/Fonts/#The Jamsil 5 Bold, Segoe UI Variable Text, Segoe UI, Malgun Gothic");
    Theme.Apply(app.Resources, "dark");
    app.Dispatcher.BeginInvoke(async () =>
    {
        bool madeDemo = false;
        try
        {
            if (Directory.Exists(Demo)) throw new InvalidOperationException(Demo + " 가 이미 있습니다. 덮어쓰지 않습니다.");
            MakeDemoFiles();
            madeDemo = true;
            await Record();
        }
        catch (Exception ex) { File.WriteAllText(error, ex.ToString()); }
        finally { if (madeDemo) Directory.Delete(Demo, recursive: true); }
        app.Shutdown();
    });
    app.Run();
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
return File.Exists(error) ? 1 : 0;

async Task Record()
{
    // solid: 화면을 찍지 않음. 권한 manual: Qutra 가 도구를 써도 묻기만 하고 실행하지 않음.
    var settings = new QuicklightSettings
    {
        Backdrop = "solid", Theme = "dark", AiEnabled = false, AiProvider = "local", QutraPermission = "manual",
        WebSearch = false, FileSearch = false, ComputerControl = false, AiKeepConversations = "forever",
    };
    var apps = new AppProvider(null);
    var engine = new SearchEngine(settings, new UsageStore(null), apps,
        rates: new ExchangeRateStore(new HttpRateSource(), Path.Combine(outDir, "rates.json")),
        extraProviders: [new TimerProvider(), new AskAiProvider(() => settings.AiReady)]);
    await engine.WarmUpAsync();
    // 설치한 앱 이름이 화면에 남지 않게 Windows 기본 앱만 남긴다.
    string[] builtin = ["메모장", "계산기", "그림판", "캡처 도구", "사진", "시계", "캘린더", "날씨", "지도", "설정", "파일 탐색기",
        "명령 프롬프트", "제어판", "작업 관리자", "원격 데스크톱 연결", "돋보기", "문자표", "카메라", "녹음기", "음성 녹음기",
        "Microsoft Store", "Microsoft Edge", "터미널", "메일", "그림판 3D", "스티커 메모", "미디어 플레이어", "빠른 지원"];
    typeof(AppProvider).GetField("_pathExes", Hidden)!.SetValue(apps, new Dictionary<string, string>());
    typeof(AppProvider).GetMethod("Publish", Hidden)!.Invoke(apps, [apps.All.Where(a => builtin.Contains(a.Name)).ToList()]);

    var window = new MainWindow(engine, settings, new UpdateService(settings), new ClipboardHistoryProvider()) { Pinned = true };
    window.InitializeHidden();
    window.ShowLauncher(); // Ai 를 붙이기 전: 앞에 있던 창을 읽지 않는다
    window.Left = -20000;

    // 흐린 배경 자리에 화면 대신 만든 배경을 넣는다.
    var wallpaper = new LinearGradientBrush(
        [new GradientStop(Color.FromRgb(0x3B, 0x4C, 0x8C), 0), new GradientStop(Color.FromRgb(0x7A, 0x4E, 0x8F), 0.55),
         new GradientStop(Color.FromRgb(0xC8, 0x6B, 0x6B), 1)], new Point(0, 0), new Point(1, 1));
    settings.Backdrop = "acrylic";
    window.ApplyBackdrop();
    var picture = new RenderTargetBitmap(2000, 1400, 96, 96, PixelFormats.Pbgra32); // 유리 효과가 끝에서 잘리지 않게 넉넉히
    var sheet = new DrawingVisual();
    using (var dc = sheet.RenderOpen()) dc.DrawRectangle(wallpaper, null, new Rect(0, 0, 2000, 1400));
    picture.Render(sheet);
    foreach (var name in new[] { "Backdrop", "ListBackdrop" }) ((Image)window.FindName(name)).Source = picture;
    typeof(MainWindow).GetField("_backdropPad", Hidden)!.SetValue(window, 48.0);
    var backdrop = (Image)window.FindName("Backdrop");
    Canvas.SetLeft(backdrop, -48 - (((FrameworkElement)window.FindName("Shell")).ActualWidth - 720) / 2);
    Canvas.SetTop(backdrop, -48);
    Call("PlaceListBackdropTop");
    Call("PlaceListBackdrop");

    var query = (TextBox)window.FindName("Query");
    var results = (ListBox)window.FindName("Results");
    AiHost? ai = null;
    bool Translating() => results.Items.Cast<ResultItem>().Any(r => r.Title == "번역 중…");

    object? Call(string method, params object?[] values) => typeof(MainWindow).GetMethod(method, Hidden)!.Invoke(window, values);

    async Task Type(string text, int pause = 1500)
    {
        query.Clear();
        for (int i = 1; i <= text.Length; i++)
        {
            query.Text = text[..i];
            query.CaretIndex = i;
            await Task.Delay(130);
        }
        await Task.Delay(pause);
    }

    // 한 장면을 frames\<이름>\ 에 시각과 함께 저장한다. 저장은 뒤에서 해서 녹화를 늦추지 않는다.
    // waiting 이 참인 동안(모델이 답을 만드는 중)은 5배속으로 저장한다.
    async Task Scene(string name, int height, Func<Task> act, Func<bool>? waiting = null)
    {
        if (only.Count > 0 && !only.Contains(name)) return;
        var dir = Path.Combine(outDir, "frames", name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var times = new List<TimeSpan>();
        var speed = new List<double>();
        var saving = new List<Task>();
        var time = System.Diagnostics.Stopwatch.StartNew();
        var clock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / Fps) };
        clock.Tick += (_, _) =>
        {
            var image = Shot(height);
            var path = Path.Combine(dir, $"{times.Count:0000}.png");
            times.Add(time.Elapsed);
            speed.Add(waiting?.Invoke() == true ? 5 : 1);
            saving.Add(Task.Run(() => Save(image, path)));
        };
        query.Clear();
        await Task.Delay(500);
        clock.Start();
        await act();
        clock.Stop();
        await Task.WhenAll(saving);
        var list = new List<string>();
        for (int i = 0; i < times.Count; i++)
        {
            var next = i + 1 < times.Count ? times[i + 1] : times[i] + TimeSpan.FromSeconds(2);
            list.Add($"file '{i:0000}.png'");
            list.Add(FormattableString.Invariant($"duration {(next - times[i]).TotalSeconds / speed[i]:0.###}"));
        }
        File.WriteAllLines(Path.Combine(dir, "list.txt"), list);
    }

    BitmapSource Shot(int height)
    {
        var bitmap = new RenderTargetBitmap(Width, height, 96, 96, PixelFormats.Pbgra32);
        var under = new DrawingVisual();
        using (var dc = under.RenderOpen()) dc.DrawRectangle(wallpaper, null, new Rect(0, 0, Width, height));
        bitmap.Render(under);
        if (window.IsVisible) bitmap.Render((Visual)window.Content);
        // 답변 창은 따로 그려 가운데에 얹는다 (위 여백이 답변 창은 28, 런처는 24).
        if (ai is not null && typeof(AiHost).GetField("_answer", Hidden)!.GetValue(ai) is AnswerWindow { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } answer)
        {
            var part = new RenderTargetBitmap((int)Math.Ceiling(answer.ActualWidth), (int)Math.Ceiling(answer.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            part.Render(answer);
            var over = new DrawingVisual();
            using (var dc = over.RenderOpen()) dc.DrawImage(part, new Rect((Width - part.PixelWidth) / 2.0, -4, part.PixelWidth, part.PixelHeight));
            bitmap.Render(over);
        }
        bitmap.Freeze();
        return bitmap;
    }

    await Scene("search", 600, async () =>
    {
        await Type("메모장");
        await Type("ㅁㅁㅈ");
        await Type("qmffnxntm", 2000);
    });

    await Scene("actions", 600, async () =>
    {
        await Type("1920*1080");
        await Type("100달러");
        await Type("5km in mile");
        await Type("5분");
        await Type("볼륨 30");
    });

    await Scene("preview", 620, async () =>
    {
        // 한 글자씩 치면 도중의 C:\ 목록에 실제 폴더가 비치므로 붙여 넣듯 한 번에 넣는다.
        query.Text = Demo + @"\주간";
        query.CaretIndex = query.Text.Length;
        await Task.Delay(1500);
        for (int i = 0; i < results.Items.Count; i++)
        {
            if (((ResultItem)results.Items[i]).Title is not ("주간 회의록.txt" or "주간 풍경.png")) continue;
            results.SelectedIndex = i;
            await Task.Delay(700);
            Call("OpenPreview");
            await Task.Delay(2500);
            Call("ClosePreview");
        }
        await Task.Delay(800);
    });

    if (only.Count > 0 && !only.Contains("translate") && !only.Contains("qutra")) { window.HideLauncher(); return; }

    settings.AiEnabled = true;
    ai = new AiHost(settings, () => window.Handle, Path.Combine(outDir, "conversations.json"));
    window.Ai = ai;
    try
    {
        await ai.Session.WarmUpAsync(); // 모델 불러오기는 녹화하지 않는다

        await Scene("translate", 600, async () =>
        {
            await Type("회의는 금요일로 미뤄졌어요 영어로", 1000);
            for (int i = 0; i < 120 && Translating(); i++) await Task.Delay(500);
            await Task.Delay(2500);
        }, Translating);

        await Scene("qutra", 680, async () =>
        {
            const string question = "회의가 금요일로 미뤄졌다는 메일 제목 3개 추천해줘";
            await Type(question, 900);
            Call("AskAi", question);
            await Task.Delay(1000);
            for (int i = 0; i < 180 && ai.IsBusy; i++) await Task.Delay(500);
            await Task.Delay(3500);
        }, () => ai.IsBusy);
    }
    finally
    {
        ai.CloseAnswer();
        ai.Session.Stop(); // 모델을 메모리에서 내린다
    }
}

static void MakeDemoFiles()
{
    Directory.CreateDirectory(Path.Combine(Demo, "주간 자료"));
    File.WriteAllText(Path.Combine(Demo, "주간 회의록.txt"),
        "주간 회의록\n\n참석: 기획, 디자인, 개발\n\n1. 새 버전 일정\n   - 화면 정리는 이번 주에 마무리\n   - 다음 주 월요일부터 확인 시작\n\n2. 할 일\n   - 안내 문서 간단하게 고치기\n   - 사용 화면 녹화하기\n");
    File.WriteAllText(Path.Combine(Demo, "주간 할 일.md"), "# 할 일\n\n- [ ] 안내 문서\n- [ ] 사용 화면\n");

    var drawing = new DrawingVisual();
    using (var dc = drawing.RenderOpen())
    {
        dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x6F, 0xB1, 0xFF), Color.FromRgb(0xFF, 0xD9, 0xA0), 90), null, new Rect(0, 0, 1200, 800));
        dc.DrawEllipse(Brushes.Gold, null, new Point(900, 250), 100, 100);
        dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x3E, 0x7C, 0x59)), null, Geometry.Parse("M0,800 L0,560 L330,360 L640,600 L860,470 L1200,660 L1200,800 Z"));
    }
    var picture = new RenderTargetBitmap(1200, 800, 96, 96, PixelFormats.Pbgra32);
    picture.Render(drawing);
    Save(picture, Path.Combine(Demo, "주간 풍경.png"));
}

static void Save(BitmapSource image, string path)
{
    var png = new PngBitmapEncoder();
    png.Frames.Add(BitmapFrame.Create(image));
    using var file = File.Create(path);
    png.Save(file);
}
