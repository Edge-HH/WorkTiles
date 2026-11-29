using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using WorkTiles.Services;
using WorkTiles.Shared;

// 旧配置补全可见颜色层；显式清除和独立透明度必须跨保存保持，不得关闭模糊。
var legacySurface = JsonSerializer.Deserialize<BoardSettingsState>("{\"ToolbarGlass\":true,\"TileBackground\":{\"Glass\":true}}")!;
Check(legacySurface.ToolbarBackgroundOpacity == 0.8 && legacySurface.TileBackground.ColorOpacity == 0.8,
    "旧设置应补全控制窗和磁贴颜色层的默认透明度");
legacySurface.ToolbarBackgroundColorCleared = true;
legacySurface.ToolbarBackgroundOpacity = 0.25;
legacySurface.TileBackground.ColorCleared = true;
legacySurface.TileBackground.ColorOpacity = 0.65;
var restoredSurface = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(legacySurface))!;
Check(restoredSurface.ToolbarBackgroundColorCleared && restoredSurface.TileBackground.ColorCleared
    && restoredSurface.ToolbarGlass && restoredSurface.TileBackground.Glass,
    "清除颜色后重新加载仍应保留清除状态和毛玻璃开关");
Check(restoredSurface.ToolbarBackgroundOpacity == 0.25 && restoredSurface.TileBackground.ColorOpacity == 0.65,
    "控制窗和磁贴透明度必须分别保存");
Console.WriteLine("PASS: surface color defaults, independent opacity, and clearing preserves glass across serialization.");
if (args.Contains("--surface-only")) return;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

string[] vividColors = ["#4ADE80", "#818CF8", "#60A5FA", "#FBBF24", "#F472B6", "#2DD4BF", "#F87171", "#65D46E", "#7567FF"];
foreach (string vivid in vividColors)
{
    string pastel = ColorPalette.ConvertHex(vivid, true);
    Check(pastel != vivid, "每个彩色预设都应支持马卡龙色系");
    Check(ColorPalette.ConvertHex(pastel, true) == pastel, "重复应用不应累计变色");
    Check(ColorPalette.ConvertHex(pastel, false) == vivid, "切回鲜艳应恢复原始颜色");
}
Check(ColorPalette.ConvertHex("#123456", true) == "#123456", "保留自定义颜色");
Check(ColorPalette.ConvertHex("#F7F7F9", true) == "#F7F7F9", "保留中性文字颜色");
Check(ColorPalette.ResolveAccent("#4ADE80", true, true) == "#A8D5BA", "旧项目中误标为手动色的内置色仍应跟随色系");
Check(ColorPalette.ResolveAccent("#123456", true, true) == "#123456", "真正的自定义磁贴颜色不应跟随色系");
const string rtf = @"{\rtf1{\colortbl;\red74\green222\blue128;\red251\green191\blue36;}\cf1 hello\highlight2 world}";
string converted = ColorPalette.ConvertRtf(rtf, true);
Check(converted.Contains(@"\cf1 hello\highlight2 world"), "保留文字和高光格式索引");
Check(ColorPalette.ConvertRtf(converted, false) == rtf, "富文本色板往返应无损");
const string body = @"{\rtf1\red74\green222\blue128}";
Check(ColorPalette.ConvertRtf(body, true) == body, "不修改颜色表之外的内容");

const string current = "\"current\":{\"temperature\":{\"value\":\"29\"},\"weather\":\"1\"}";
using (JsonDocument json = JsonDocument.Parse("{" + current + "}"))
{
    WeatherSnapshot snapshot = XiaomiWeatherService.ParseSnapshot(json.RootElement);
    Check(snapshot.Alerts.Count == 0 && snapshot.Condition == "多云" && snapshot.TemperatureCelsius == 29,
        "无预警响应应正常显示实况");
}
using (JsonDocument json = JsonDocument.Parse("{" + current + ",\"alerts\":[{\"title\":\"强对流黄色预警\",\"detail\":\"防范雷暴大风\"},{\"type\":\"海区大风\",\"level\":\"橙色\"},null]}"))
{
    WeatherSnapshot snapshot = XiaomiWeatherService.ParseSnapshot(json.RootElement);
    Check(snapshot.Alerts.Count == 2 && snapshot.Alerts[0].Detail == "防范雷暴大风" && snapshot.Alerts[1].Title == "海区大风橙色",
        "强对流和海区大风均应保留，缺少标题时使用类型和级别");
}
Console.WriteLine("PASS: palette round trips, rich-text preservation, and extreme weather alerts.");
if (args.Contains("--live"))
{
    WeatherSnapshot live = await new XiaomiWeatherService().GetCurrentAsync("101280601");
    Console.WriteLine($"LIVE: {live.Condition}, {live.TemperatureCelsius} C, {live.Alerts.Count} alerts.");
}


const string whiteText = @"{\rtf1{\colortbl;\red247\green247\blue249;\red74\green222\blue128;}\cf1 old text\cf2 color}";
string lightText = DefaultContentColors.AdaptRtf(whiteText, true);
Check(lightText.Contains(@"\red0\green0\blue0"), "Existing default text becomes black");
Check(lightText.Contains(@"\red74\green222\blue128"), "Colored content remains unchanged");
Check(DefaultContentColors.AdaptRtf(lightText, true, saving: true) == whiteText, "Light editing preserves dark default text");
Check(DefaultContentColors.IsDefaultWhite(245, 245, 247), "Legacy white ink is recognized");
Check(!DefaultContentColors.IsDefaultWhite(248, 113, 113), "Colored ink is preserved");
var gate = new NoiseAlertGate();
Check(gate.ShouldPlay(70, 60, true, 0), "First noise triggers immediately");
Check(!gate.ShouldPlay(70, 60, true, 0.3), "Avoid playback feedback and overlapping sound");
Check(!gate.ShouldPlay(40, 60, true, 0.8), "Quiet input rearms without playing");
Check(gate.ShouldPlay(70, 60, true, 0.9), "New noise must not wait ten seconds");
Check(!gate.ShouldPlay(70, 60, true, 1.8), "Limit continuous reminders");
Check(gate.ShouldPlay(70, 60, true, 3), "Repeat after two seconds of persistent noise");
Check(!gate.ShouldPlay(70, 60, false, 4), "Disabled alert stays silent");
byte[] pcm = NoiseAlertTone.CreatePcm();
Check(pcm.Length == NoiseAlertTone.SampleRate * NoiseAlertTone.DurationSeconds * 2, "Tone is 520 ms");
int audibleRuns = 0;
bool previousAudible = false;
for (int offset = 0; offset < pcm.Length; offset += 480)
{
    bool audible = false;
    for (int i = offset; i < Math.Min(offset + 480, pcm.Length); i += 2)
        audible |= Math.Abs((int)BitConverter.ToInt16(pcm, i)) > 50;
    if (audible && !previousAudible) audibleRuns++;
    previousAudible = audible;
}
Check(audibleRuns == 3, "PCM has exactly three distinct beeps");
BoardSettingsState settings = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(new BoardSettingsState { NoiseAlertVolume = .35 }))!;
Check(Math.Abs(settings.NoiseAlertVolume - .35) < .001, "提示音音量应持久化");
Check(GitHubUpdateService.IsInstallable("WorkTiles-win-x64-2.0.1.zip"), "便携版 Release 应被更新器识别");
Console.WriteLine("PASS: light theme content, immediate noise rearming, and three-beep PCM.");

var defaults = JsonSerializer.Deserialize<BoardSettingsState>("{}")!;
Check(defaults.LayoutMode == "Split" && defaults.ToolbarIconOnly && defaults.UpdateSource == "GitHub" && defaults.GridSize == 48 && defaults.SplitOrientation == "Horizontal" && !defaults.SplitSwapped, "旧配置应使用兼容的布局、左右分屏、无字模式与更新源默认值");
var placement = new RegionPlacement { X = 100, Y = 80, Width = 200, Height = 100 };
WidgetLayout.Move(placement, 50, 20, 1000, 800);
Check(placement.X == 150 && placement.Y == 100, "组件拖动应准确累计位移");
WidgetLayout.Resize(placement, 80, 40, 1000, 800);
Check(placement.Width == 280 && placement.Height == 140, "组件缩放应准确累计尺寸");
WidgetLayout.Move(placement, -1000, -1000, 1000, 800);
Check(placement.X == 0 && placement.Y == 0, "组件移动不能越过左上边界");
WidgetLayout.Resize(placement, -1000, -1000, 1000, 800);
Check(placement.Width == 80 && placement.Height == 48, "组件应保留最小可操作尺寸");
var centered = new RegionPlacement { X = 240, Y = 100, Width = 320, Height = 160 };
WidgetLayout.MoveVerticallyCentered(centered, 35, 1000, 800);
Check(centered.X == 340 && centered.Y == 135, "受约束组件只能沿中轴线上下移动");
WidgetLayout.ResizeCentered(centered, 80, 0, 2, 200, 1000, 800);
Check(centered.Width == 400 && centered.Height == 200 && centered.X == 300, "受约束组件应等比缩放并保持中轴居中");
var aspectResize = new RegionPlacement { X = 120, Y = 100, Width = 300, Height = 150 };
WidgetLayout.ResizeAspect(aspectResize, 30, 0, 2, 160, 1000, 800, centerX: false);
Check(aspectResize.X == 120 && Math.Abs(aspectResize.Width - 324) < .01 && Math.Abs(aspectResize.Height - 162) < .01,
    "自由组件缩放应把指针位移投影到内容对角线并保持左上锚点");
WidgetLayout.ResizeAspect(aspectResize, 0, -10, 2, 160, 1000, 800, centerX: false);
Check(Math.Abs(aspectResize.Width - 320) < .01 && Math.Abs(aspectResize.Height - 160) < .01 &&
    Math.Abs(aspectResize.Width / aspectResize.Height - 2) < .001,
    "纵向拖动缩放手柄时外框仍紧贴内容比例");
var centeredAspect = new RegionPlacement { X = 100, Y = 100, Width = 300, Height = 150 };
WidgetLayout.ResizeAspect(centeredAspect, 30, 0, 2, 160, 1000, 800, centerX: true);
Check(Math.Abs(centeredAspect.Width - 324) < .01 && Math.Abs(centeredAspect.Height - 162) < .01 &&
    Math.Abs(centeredAspect.X - 338) < .01,
    "锁定中轴线时缩放保持比例并围绕中轴线");
var gestureResize = new RegionPlacement { X = 120, Y = 100, Width = 300, Height = 150 };
var gestureResizeState = new WidgetLayout.AspectResizeState();
WidgetLayout.BeginAspectResize(gestureResize, gestureResizeState);
WidgetLayout.ResizeAspect(gestureResize, 2, 1, 2, 160, 1000, 800, centerX: false, state: gestureResizeState);
WidgetLayout.ResizeAspect(gestureResize, 0, 8, 2, 160, 1000, 800, centerX: false, state: gestureResizeState);
Check(Math.Abs(gestureResize.Width - 305.2) < .01 && Math.Abs(gestureResize.Height - 152.6) < .01,
    "缩放手势应累计指针位移并对角线投影，不能因后续纵向抖动突然放大");
var verticalResize = new RegionPlacement { X = 120, Y = 100, Width = 300, Height = 150 };
var verticalResizeState = new WidgetLayout.AspectResizeState();
WidgetLayout.BeginAspectResize(verticalResize, verticalResizeState);
WidgetLayout.ResizeAspect(verticalResize, 1, 3, 2, 160, 1000, 800, centerX: false, state: verticalResizeState);
Check(Math.Abs(verticalResize.Width - 302) < .01 && Math.Abs(verticalResize.Height - 151) < .01,
    "纵向拖动也通过投影平滑等比缩放，不会按宽高比倍数突跳");
var scaled = new RegionPlacement { X = 100, Y = 80, Width = 200, Height = 100, LayoutWidth = 1000, LayoutHeight = 800 };
WidgetLayout.ScaleToContainer(scaled, 500, 400);
Check(scaled.X == 50 && scaled.Y == 40 && scaled.Width == 100 && scaled.Height == 50, "窗口缩放时组件按容器比例缩放位置和大小");
WidgetLayout.ScaleToContainer(scaled, 1000, 800);
Check(scaled.X == 100 && scaled.Y == 80 && scaled.Width == 200 && scaled.Height == 100, "窗口放大后组件回到相同比例");
var docked = new RegionPlacement { X = 120, Y = 100, Width = 200, Height = 100 };
WidgetLayout.MoveDocked(docked, 10, 12, 1000, 800, true, out bool axisX, out bool axisY);
Check(docked.X == 400 && docked.Y == 112 && axisX && !axisY, "锁定中轴线时组件只沿竖直中轴线上下移动");
var freeDocked = new RegionPlacement { X = 390, Y = 100, Width = 200, Height = 100 };
WidgetLayout.MoveDocked(freeDocked, 2, 0, 1000, 800, false, out bool snapX, out bool snapY);
Check(freeDocked.X == 400 && snapX && !snapY, "关闭锁定后靠近中轴线仍会吸附");
var releasedX = new RegionPlacement { X = 400, Y = 100, Width = 200, Height = 100 };
var releasedXDrag = new WidgetLayout.DockedDragState();
WidgetLayout.BeginDockedDrag(releasedX, 1000, 800, releasedXDrag);
bool releasedSnapX = true;
int releaseSteps = (int)Math.Round(WidgetLayout.CenterSnapReleaseDistance);
for (int i = 0; i < releaseSteps; i++)
    WidgetLayout.MoveDocked(releasedX, 1, 0, 1000, 800, false, releasedXDrag, out releasedSnapX, out _);
Check(Math.Abs(releasedX.X - (400 + WidgetLayout.CenterSnapReleaseDistance)) < .001 && !releasedSnapX,
    "向外移动与触发距离相同的距离后摆脱竖直中轴线吸附");
WidgetLayout.MoveDocked(releasedX, 0, 1, 1000, 800, false, releasedXDrag, out _, out _);
Check(Math.Abs(releasedX.X - (400 + WidgetLayout.CenterSnapReleaseDistance)) < .001,
    "沿另一根轴移动时不会重新吸回已离开的中轴线");
for (int i = 0; i < 10; i++)
    WidgetLayout.MoveDocked(releasedX, 1, 0, 1000, 800, false, releasedXDrag, out _, out _);
WidgetLayout.MoveDocked(releasedX, -12, 0, 1000, 800, false, releasedXDrag, out bool resnapX, out _);
Check(releasedX.X == 400 && resnapX, "离开吸附范围后再靠近中线仍能正常吸附");
var releasedY = new RegionPlacement { X = 100, Y = 350, Width = 200, Height = 100 };
var releasedYDrag = new WidgetLayout.DockedDragState();
WidgetLayout.BeginDockedDrag(releasedY, 1000, 800, releasedYDrag);
bool releasedSnapY = true;
for (int i = 0; i < releaseSteps; i++)
    WidgetLayout.MoveDocked(releasedY, 0, 1, 1000, 800, false, releasedYDrag, out _, out releasedSnapY);
Check(Math.Abs(releasedY.Y - (350 + WidgetLayout.CenterSnapReleaseDistance)) < .001 && !releasedSnapY,
    "向外移动与触发距离相同的距离后摆脱水平中轴线吸附");
var quickResnap = new RegionPlacement { X = 400, Y = 100, Width = 200, Height = 100 };
var quickResnapDrag = new WidgetLayout.DockedDragState();
WidgetLayout.BeginDockedDrag(quickResnap, 1000, 800, quickResnapDrag);
for (int i = 0; i < releaseSteps; i++)
    WidgetLayout.MoveDocked(quickResnap, 1, 0, 1000, 800, false, quickResnapDrag, out _, out _);
WidgetLayout.MoveDocked(quickResnap, -2, 0, 1000, 800, false, quickResnapDrag, out bool quickSnapX, out _);
Check(quickResnap.X == 400 && quickSnapX, "松开吸附后反向靠近内圈可立即重新吸附");
var freeAspect = new RegionPlacement { X = 120, Y = 100, Width = 400, Height = 200 };
WidgetLayout.FitAspect(freeAspect, 2, 200, 1000, 800, centerX: false);
Check(freeAspect.X == 120 && freeAspect.Width == 400 && freeAspect.Height == 200, "关闭锁定后窗口缩放不会把组件拉回中轴线");
Check(WidgetLayout.CompleteSplit(0) == "Board" && WidgetLayout.CompleteSplit(1) == "Clock" && WidgetLayout.CompleteSplit(.5) == "Split", "分隔条两端应切换单区，中间保留分屏");
Check(WidgetLayout.CompleteSplit(0, clockFirst: false) == "Clock" && WidgetLayout.CompleteSplit(1, clockFirst: false) == "Board" && WidgetLayout.CompleteSplit(.5, clockFirst: false) == "Split", "对调区域后分隔条两端的单区结果也应相反");
defaults.Widgets["FutureComponent"] = placement;
defaults.TileBackground = new() { Color = "#123456", ImageMode = "Fit", Glass = true, Blur = 43.2 };
defaults.InfiniteBoard = true; defaults.ToolbarScale = 1.37; defaults.UpdateSource = "Gitee";
defaults.SplitOrientation = "Vertical"; defaults.SplitSwapped = true;
var restored = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(defaults))!;
Check(restored.Widgets.ContainsKey("FutureComponent") && restored.TileBackground.Blur == 43.2 && restored.InfiniteBoard && restored.ToolbarScale == 1.37 && restored.UpdateSource == "Gitee" && restored.SplitOrientation == "Vertical" && restored.SplitSwapped, "组件扩展、外观、无限画板、分屏方向与更新源应完整持久化");
var widgetSnapshot = WidgetLayout.Copy(defaults.Widgets);
placement.X = 500;
Check(widgetSnapshot["FutureComponent"].X == 0, "放弃组件编辑所用的快照必须独立于当前模型");
Console.WriteLine("PASS: settings migration, widget movement/resizing, split endpoints, precision and persistence.");

Check(!defaults.ToolbarAutoHide && !defaults.PauseNoiseWhenMinimized && defaults.ToolbarAutoHideSeconds == 5,
    "旧配置保持控制窗常驻和最小化继续监测");
var presentationSettings = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(new BoardSettingsState
{
    ToolbarAutoHide = true, ToolbarAutoHideSeconds = 17, ToolbarHideAnimation = "Fly", PauseNoiseWhenMinimized = true
}))!;
Check(presentationSettings.ToolbarAutoHide && presentationSettings.ToolbarAutoHideSeconds == 17 &&
    presentationSettings.ToolbarHideAnimation == "Fly" && presentationSettings.PauseNoiseWhenMinimized, "自动隐藏和最小化暂停设置往返持久化");
Check(!ToolbarAutoHidePolicy.ShouldHide(true, true, false, 4.99, 5) &&
    ToolbarAutoHidePolicy.ShouldHide(true, true, false, 5, 5), "空闲时间到达阈值才隐藏");
Check(!ToolbarAutoHidePolicy.ShouldHide(false, true, false, 100, 5) &&
    !ToolbarAutoHidePolicy.ShouldHide(true, false, false, 100, 5) &&
    !ToolbarAutoHidePolicy.ShouldHide(true, true, true, 100, 5), "关闭开关、设置和编辑模式、持续操作都不得隐藏");
Check(ToolbarAutoHidePolicy.NormalizeDelay(double.NaN) == 5 && ToolbarAutoHidePolicy.NormalizeDelay(-1) == 1 &&
    ToolbarAutoHidePolicy.NormalizeDelay(9999) == 600, "非法等待时间使用可用的默认值或边界");
Check(ToolbarAutoHidePolicy.ExitOffset(20, 300, 100, 100, 1000, 800) == (-121d, 0d), "最近左边框时完整飞出窗口");
Check(ToolbarAutoHidePolicy.ExitOffset(880, 300, 100, 100, 1000, 800) == (121d, 0d), "最近右边框时完整飞出窗口");
Check(ToolbarAutoHidePolicy.ExitOffset(450, 20, 100, 100, 1000, 800) == (0d, -121d), "最近上边框时完整飞出窗口");
Check(ToolbarAutoHidePolicy.ExitOffset(450, 680, 100, 100, 1000, 800) == (0d, 121d), "最近下边框时完整飞出窗口");
Console.WriteLine("PASS: presentation settings persistence, idle boundaries, interaction guards and nearest-edge animation geometry.");

string mediaRoot = Path.Combine(Path.GetTempPath(), "worktiles-media-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(mediaRoot);
try
{
    string a = Path.Combine(mediaRoot, "a.png"), b = Path.Combine(mediaRoot, "b.jpg"), video = Path.Combine(mediaRoot, "clip.mp4");
    File.WriteAllText(a, "image a"); File.WriteAllText(b, "image b"); File.WriteAllText(video, "video");
    MediaLibrary library = new(Path.Combine(mediaRoot, "data"));
    string ownedA = await library.ImportAsync(a);
    string ownedB = await library.ImportAsync(b);
    Check(library.RecentImages().SequenceEqual(new[] { ownedB, ownedA }), "最近图片按选择顺序排列");
    Check(await library.ImportAsync(ownedA) == ownedA && library.RecentImages()[0] == ownedA, "重复选择复用文件并移到首位");
    string ownedVideo = await library.ImportAsync(video, MediaScope.Tile);
    Check(library.RecentMedia(MediaScope.Tile)[0] == ownedVideo, "视频导入后进入最近媒体首位");
    Check(new MediaLibrary(Path.Combine(mediaRoot, "data")).RecentMedia(MediaScope.Tile)[0] == ownedVideo, "视频历史跨服务实例持久化");
    Check(library.RecentImages().Count == 2 && !library.RecentImages().Contains(ownedVideo), "视频不混入最近图片缩略图");
    Check(!library.RecentMedia(MediaScope.Background).Contains(ownedVideo), "磁贴的视频不出现在背景板最近媒体");
    File.Delete(a);
    Check(File.Exists(ownedA), "原图片删除不影响历史副本");
    Check(new MediaLibrary(Path.Combine(mediaRoot, "data")).RecentImages()[0] == ownedA, "历史跨服务实例持久化");
    Check(MediaLibrary.DisplayName(ownedA) == "a.png", "资源内部标识不会显示成媒体名称");
    bool refusedVideo = false;
    try { await library.ImportAsync(video); } catch (InvalidDataException) { refusedVideo = true; }
    Check(refusedVideo, "图片入口拒绝视频");
    string c = Path.Combine(mediaRoot, "c.webp"); File.WriteAllText(c, "image c");
    string ownedC = await library.ImportAsync(c, MediaScope.Background);
    Check(library.RecentMedia(MediaScope.Background)[0] == ownedC && library.RecentImages()[0] == ownedC, "背景板导入进入背景板最近媒体，图片仍进图片历史");
    Check(!library.RecentMedia(MediaScope.Tile).Contains(ownedC), "背景板的图片不出现在磁贴最近媒体");
    bool refusedCrossScope = false;
    try { await library.UseRecentAsync(ownedVideo, MediaScope.Background); } catch (FileNotFoundException) { refusedCrossScope = true; }
    Check(refusedCrossScope, "另一使用面的媒体不能从本使用面复选");
    BackgroundSettings playlistSettings = new() { PlaylistEnabled = true, Playlist = [ownedA, b, video, b, Path.Combine(mediaRoot, "missing.png")],
        Shuffle = false, SwitchOnTimer = true, SwitchIntervalSeconds = 12, SwitchOnMediaEnded = false };
    BackgroundPlaylist playback = new();
    Check(playback.Configure(playlistSettings) && playback.Current == ownedA, "播放列表去重并忽略缺失文件");
    Check(playback.Advance(false) && playback.Current == b && playback.Advance(false) && playback.Current == video && playback.Advance(false) && playback.Current == ownedA, "顺序播放到末尾后回到首项");
    playback.Advance(false);
    playlistSettings.Color = "#112233";
    Check(!playback.Configure(playlistSettings) && playback.Current == b, "外观变化不重置播放进度");
    playlistSettings.Playlist = [video, b, ownedA];
    playback.Configure(playlistSettings);
    Check(playback.Current == b && playback.Advance(false) && playback.Current == ownedA, "排序保留当前媒体且下一项遵循新顺序");
    for (int i = 0; i < 40; i++)
    {
        string previous = playback.Current;
        Check(playback.Advance(true) && playback.Current != previous, "随机播放不连续重复同一项");
    }
    // 重新配置会保留当前项（见上面的外观变化断言），因此这里用独立实例确保从首项开始，断言不受随机播放的落点影响。
    BackgroundPlaylist exhausted = new();
    Check(exhausted.Configure(new() { PlaylistEnabled = true, Playlist = [ownedA, b, video] }) && exhausted.Current == ownedA, "新建播放列表从首项开始");
    Check(exhausted.Advance(false, true) && exhausted.Current == b && exhausted.Advance(false, true) && exhausted.Current == video && !exhausted.Advance(false, true), "全部失败后停止换曲避免死循环");
    BackgroundSettings roundTrip = JsonSerializer.Deserialize<BackgroundSettings>(JsonSerializer.Serialize(playlistSettings))!;
    Check(roundTrip.Playlist.SequenceEqual(playlistSettings.Playlist) && roundTrip.SwitchOnTimer && !roundTrip.SwitchOnMediaEnded && roundTrip.SwitchIntervalSeconds == 12, "队列顺序与切换开关往返保存");
    playback.Configure(new() { ImagePath = b });
    Check(playback.Current == b && !playback.Advance(true), "旧版单图设置兼容且单项不会随机越界");
    Check(BackgroundPlaylist.NormalizeInterval(double.NaN) == 60 && BackgroundPlaylist.NormalizeInterval(-1) == 1 && BackgroundPlaylist.NormalizeInterval(double.MaxValue) == 86400, "异常间隔归一化");
    for (int i = 0; i < 10; i++)
    {
        string image = Path.Combine(mediaRoot, $"recent-{i}.png"); File.WriteAllText(image, i.ToString());
        await library.ImportAsync(image);
    }
    Check(library.RecentImages().Count == 8 && MediaLibrary.DisplayName(library.RecentImages()[0]) == "recent-9.png", "历史最多保留八张最新图片");
    File.Delete(library.RecentImages()[0]);
    Check(library.RecentImages().Count == 7, "删除的历史文件不显示无效入口");
    string projectFile = Path.Combine(mediaRoot, "project.json");
    File.WriteAllText(projectFile, JsonSerializer.Serialize(new { type = "video", file = "clip.mp4", title = "测试壁纸" }));
    Check(WallpaperEngineLibrary.ReadProject(mediaRoot)?.Path == video, "识别 Wallpaper Engine 视频项目");
    File.WriteAllText(projectFile, JsonSerializer.Serialize(new { type = "scene", file = "clip.mp4" }));
    Check(WallpaperEngineLibrary.ReadProject(mediaRoot) is null, "场景壁纸不当成视频导入");
    File.WriteAllText(projectFile, JsonSerializer.Serialize(new { type = "video", file = "../outside.mp4" }));
    Check(WallpaperEngineLibrary.ReadProject(mediaRoot) is null, "拒绝项目目录逃逸");
    File.WriteAllText(projectFile, "{broken");
    Check(WallpaperEngineLibrary.ReadProject(mediaRoot) is null, "损坏项目不阻断扫描");
    // ReadProject 先判断 File.Exists，不打开缺失文件；直接断言返回值即可，避免全局首次机会异常计数混入无关探测。
    Check(WallpaperEngineLibrary.ReadProject(Path.Combine(mediaRoot, "absent")) is null, "扫描忽略缺少清单的项目");
    string webRoot = Path.Combine(mediaRoot, "web-source");
    Directory.CreateDirectory(webRoot);
    string webEntry = Path.Combine(webRoot, "index.html");
    File.WriteAllText(webEntry, "<html>wallpaper</html>");
    File.WriteAllText(Path.Combine(webRoot, "resource.js"), "// resource");
    string preview = Path.Combine(webRoot, "cover.png");
    File.WriteAllText(preview, "preview");
    File.WriteAllText(Path.Combine(webRoot, "project.json"), "{\"type\":\"web\",\"file\":\"index.html\",\"title\":\"网页\",\"preview\":\"cover.png\"}");
    int changes = 0;
    library.Changed += () => changes++;
    string ownedWeb = await library.ImportWallpaperAsync(new("网页", webEntry, "web", webRoot, preview), MediaScope.Background);
    Check(changes == 1 && library.RecentMedia(MediaScope.Background)[0] == ownedWeb, "网页完整导入后更新最近媒体并通知视图");
    Check(library.DisplayTitle(ownedWeb) == "网页", "导入的壁纸按壁纸名浏览，而不是入口文件名");
    Check(MediaLibrary.PreviewFile(ownedWeb) == ownedWeb + ".preview.png" && File.Exists(ownedWeb + ".preview.png"), "动态壁纸留下一帧静态预览");
    Check(!library.RecentMedia(MediaScope.Tile).Contains(ownedWeb), "背景板的动态壁纸不出现在磁贴最近媒体");
    File.Delete(webEntry);
    await library.UseRecentAsync(ownedVideo, MediaScope.Tile);
    Check(library.RecentMedia(MediaScope.Tile)[0] == ownedVideo, "再次选择视频移到首位");
    Check(await library.UseRecentAsync(ownedWeb, MediaScope.Background) == ownedWeb && library.RecentMedia(MediaScope.Background)[0] == ownedWeb
        && Directory.GetDirectories(Path.GetDirectoryName(Path.GetDirectoryName(ownedWeb))!).Length == 1
        && File.Exists(Path.Combine(Path.GetDirectoryName(ownedWeb)!, "resource.js")), "原网页入口删除后复用完整项目且不重复复制");
    Check(!library.RecentImages().Contains(ownedWeb) && !library.RecentImages().Contains(ownedVideo), "附件图片入口过滤网页和视频");
    bool refusedWallpaper = false;
    try { await library.ImportWallpaperAsync(new("网页", webEntry, "web", webRoot, ""), MediaScope.Images); } catch (InvalidDataException) { refusedWallpaper = true; }
    Check(refusedWallpaper, "图片入口拒绝动态壁纸");
    Check(new MediaLibrary(Path.Combine(mediaRoot, "data")).RecentMedia(MediaScope.Background)[0] == ownedWeb
        && new MediaLibrary(Path.Combine(mediaRoot, "data")).RecentMedia(MediaScope.Tile)[0] == ownedVideo, "磁贴与背景板最近媒体分别持久化");
    Console.WriteLine("PASS: recent image ownership/history, mixed playlists, shuffle, persistence and Wallpaper Engine import boundaries.");
}
finally { Directory.Delete(mediaRoot, true); }

// 自动填充：学科库、拼音三档匹配、作业切词统计、阈值晋升、过期与屏蔽。
var autofillSettings = new AutofillSettings();
var autofill = new AutofillService(autofillSettings);
Check(autofill.EnsureBuiltIns() && autofillSettings.Subject.Subjects.Count == 16, "首次启动生成 16 个内置学科");
Check(!autofill.EnsureBuiltIns() && autofillSettings.Subject.Subjects.Count == 16, "重复初始化不重复生成内置学科");
Check(autofillSettings.Subject.Subjects.All(item => item.Color.Length == 7 && item.Enabled), "内置学科都有默认颜色并默认启用");
Check(autofill.MatchSubjects("语文").Count == 0, "总开关关闭时不返回学科候选");

const string customSubject = "道法";
autofillSettings.Subject.Subjects.Add(new SubjectSuggestion
{
    Name = customSubject, Enabled = true, Color = "#818CF8", Source = AutofillService.ManualSource
});
Check(autofillSettings.Subject.Subjects.Count(item => item.Name == customSubject) == 1, "手动添加的学科进入学科库");
Check(autofillSettings.Subject.Subjects.All(item => item.Source is AutofillService.BuiltInSource or AutofillService.ManualSource),
    "学科库只包含内置与手动添加的学科，不会自动收录项目科目");

autofillSettings.Subject.Enabled = true;
Check(autofill.MatchSubjects("语").First().Name == "语文", "中文前缀匹配");
Check(autofill.MatchSubjects("yw").First().Name == "语文", "拼音首字母匹配");
Check(autofill.MatchSubjects("yuw").First().Name == "语文", "拼音全拼前缀匹配");
Check(autofill.MatchSubjects("数学").Count == 0, "与输入完全相同的学科不再提示");
Check(!autofill.MatchSubjects("xjs").Any(item => item.Name == "信息技术"), "正常档不允许首字母跳字");
autofillSettings.Subject.MatchLevel = "Loose";
Check(autofill.MatchSubjects("xjs").Any(item => item.Name == "信息技术"), "宽松档允许首字母跳字");
Check(autofill.MatchSubjects("y").Count >= 2, "宽松档输入 1 个字母即提示");
autofillSettings.Subject.MatchLevel = "Strict";
Check(autofill.MatchSubjects("y").Count == 0 && autofill.MatchSubjects("yw").Any(item => item.Name == "语文"),
    "严格档至少 2 个字符并只认完整前缀");
autofillSettings.Subject.MatchLevel = "Normal";
Check(autofill.MatchSubjects(new string('长', 30)).Count == 0, "超长输入不触发补全");

Check(AutofillService.Tokenize("背诵《赤壁赋》第二段").SequenceEqual(["背诵", "赤壁赋", "第二段"]), "按标点切分中文片段");
Check(AutofillService.Tokenize("数学双练一测P30").SequenceEqual(["数学双练一测"]), "页码字母不并入作业名称");
Check(AutofillService.Tokenize("双练一测第3页").SequenceEqual(["双练一测"]), "页码前的序号词与量词不并入作业名称");
Check(AutofillService.Tokenize("双练一测第3页答案").SequenceEqual(["双练一测", "答案"]), "页码之后的词仍然保留");
Check(AutofillService.Tokenize("Unit 5 单词").SequenceEqual(["Unit", "单词"]), "英文单词与数字分开切分");
Check(!AutofillService.IsRecordable("P") && !AutofillService.IsRecordable("30")
    && !AutofillService.IsRecordable(HomeworkState.PlaceholderText), "单字母、数字与占位文案不记录");
Check(AutofillService.IsRecordable("Unit") && AutofillService.IsRecordable("练习题"), "英文短语与中文词可记录");
Check(!AutofillService.IsRecordable("这是一个超过十二个字符的作业名称"), "过长片段视为句子不记录");

autofillSettings.Homework.Enabled = true;
Check(autofill.RecordHomework("完成 P30 练习题", "数学"), "首次输入累计待收录词条");
Check(autofillSettings.Homework.Items.Any(item => item.Text == "练习题" && item.Count == 1 && !item.Promoted), "首次输入只累计不收录");
Check(autofillSettings.Homework.Items.All(item => item.Text is not ("P" or "30")), "页码碎片不入库");
Check(autofillSettings.Homework.Items.All(item => item.Text != HomeworkState.PlaceholderText), "占位文案不进入待收录列表");
Check(autofill.MatchHomework("练习", "数学").Count == 0, "未达阈值的词条不参与补全");
autofill.RecordHomework("完成 P31 练习题", "数学");
autofill.RecordHomework("完成 P32 练习题", "数学");
Check(autofillSettings.Homework.Items.Single(item => item.Text == "练习题").Promoted, "达到默认 3 次后自动收录");
Check(autofill.MatchHomework("练习", "数学").Single().Text == "练习题", "已收录词按前缀补全");
Check(autofill.MatchHomework("lianxi", "数学").Single().Text == "练习题", "已收录词支持拼音全拼补全");
HomeworkSuggestion repeated = autofillSettings.Homework.Items.Single(item => item.Text == "练习题");
int repeatedBefore = repeated.Count;
autofill.RecordHomework("练习题 练习题 练习题", "数学");
Check(repeated.Count == repeatedBefore + 1, "同一条作业内重复出现的词只累计一次");
Check(autofill.MatchSubjects("yu'wen").Single().Name == "语文", "输入法撇号分隔的拼音可以命中学科");
Check(autofill.MatchSubjects("ｙｕ'ｗｅｎ").Single().Name == "语文", "全角拼音同样可以命中学科");
Check(autofill.RecommendSubjects(12).Count >= 12 && autofill.RecommendSubjects(12).All(item => item.Enabled),
    "空标题推荐列表只包含已启用的学科");

// 学科颜色：未开启随机配色时沿用学科颜色；开启后每次补全都从预设色板里取一个且不连续重复。
SubjectSuggestion randomSubject = autofillSettings.Subject.Subjects.First(item => item.Name == "语文");
Check(autofill.ResolveSubjectColor(randomSubject) == randomSubject.Color, "未开启随机配色时套用学科自身的颜色");
randomSubject.RandomColor = true;
List<string> randomPicks = Enumerable.Range(0, 24).Select(_ => autofill.ResolveSubjectColor(randomSubject)).ToList();
Check(randomPicks.All(pick => ColorPalette.Presets.Contains(pick)), "随机配色只从预设色板里取色");
Check(!randomPicks.Where((pick, index) => index > 0 && pick == randomPicks[index - 1]).Any(),
    "随机配色不连续重复同一个颜色");
Check(randomPicks.Distinct().Count() > 1, "随机配色会落在多个预设颜色上");
randomSubject.RandomColor = false;

HomeworkSuggestion renamed = autofillSettings.Homework.Items.Single(item => item.Text == "练习题");
Check(autofill.RenameHomework(renamed, "练习册") && renamed.Text == "练习册", "已收录的作业名称可以改写");
Check(autofill.MatchHomework("练习", "数学").Single().Text == "练习册", "改写后按新名称补全");
Check(autofill.RenameHomework(renamed, "练习册") == false, "名称未变化时不重复保存");
Check(autofill.RecordHomework("在这里输入作业内容", "数学") == false, "占位文案不触发统计");

// 新增作业只给灰色提示：正文为空，旧版本写进正文的提示文案在读取时还原成空内容。
HomeworkState blank = new();
Check(blank.Content.Length == 0 && blank.RtfContent.Length == 0, "新建作业的正文与富文本都是空的");
HomeworkState legacy = new() { Content = HomeworkState.PlaceholderText, RtfContent = @"{\rtf1 在这里输入作业内容}" };
legacy.ClearLegacyPlaceholder();
Check(legacy.Content.Length == 0 && legacy.RtfContent.Length == 0, "旧项目里的占位提示还原成空内容");
HomeworkState written = new() { Content = "在这里输入作业内容后交作业", RtfContent = "rtf" };
written.ClearLegacyPlaceholder();
Check(written.Content == "在这里输入作业内容后交作业" && written.RtfContent == "rtf", "含有提示字样的真实作业不被清空");

autofillSettings.Homework.Isolation = "Subject";
autofill.RecordHomework("同步练习册", "数学");
Check(autofillSettings.Homework.Items.Any(item => item.Text == "同步练习册" && !item.IsGlobal && item.Subjects.Contains("数学")),
    "分学科隔离写入学科桶");
Check(!autofill.MatchHomework("同步", "英语").Any(), "分学科隔离下其他学科看不到该词");
autofill.RecordHomework("同步练习册", "英语");
Check(autofillSettings.Homework.Items.Count(item => item.Text == "同步练习册") == 2, "不同学科分别计数");
autofillSettings.Homework.Isolation = "Global";

autofill.BlockHomework("同步练习册");
Check(autofill.IsBlocked("同步练习册") && autofillSettings.Homework.Items.All(item => item.Text != "同步练习册"),
    "不再收录会移除词条并记住屏蔽");
autofill.RecordHomework("同步练习册", "数学");
Check(autofillSettings.Homework.Items.All(item => item.Text != "同步练习册"), "被屏蔽的词不会再次入库");
autofill.UnblockHomework("同步练习册");
Check(!autofill.IsBlocked("同步练习册") && autofillSettings.Homework.Blocked.Count == 0, "恢复收录清除屏蔽");

Check(AutofillService.RecordThreshold("Loose") == 2 && AutofillService.RecordThreshold("Strict") == 5
    && AutofillService.RemainingCount(new HomeworkSuggestion { Source = AutofillService.AutoSource, Count = 1 }, "Normal") == 2,
    "三档阈值与剩余次数计算");
DateTime staleTime = DateTime.Now.AddDays(-20);
autofillSettings.Homework.Items.Add(new HomeworkSuggestion
{
    Text = "过期候选", Source = AutofillService.AutoSource, IsGlobal = true, Count = 1,
    FirstSeenAt = staleTime, LastSeenAt = staleTime
});
autofillSettings.Homework.Items.Add(new HomeworkSuggestion
{
    Text = "过期收录", Source = AutofillService.AutoSource, IsGlobal = true, Count = 3, Promoted = true,
    FirstSeenAt = DateTime.Now.AddDays(-120), LastSeenAt = DateTime.Now.AddDays(-120)
});
autofillSettings.Homework.Items.Add(new HomeworkSuggestion
{
    Text = "手动长期项", Source = AutofillService.ManualSource, IsGlobal = true, Count = 1, Promoted = true,
    FirstSeenAt = DateTime.Now.AddDays(-400), LastSeenAt = DateTime.Now.AddDays(-400)
});
Check(autofill.Prune(DateTime.Now), "过期清理会移除超期词条");
Check(autofillSettings.Homework.Items.All(item => item.Text is not ("过期候选" or "过期收录")),
    "未收录 14 天与已收录 90 天的自动词条被清理");
Check(autofillSettings.Homework.Items.Any(item => item.Text == "手动长期项"), "手动添加的作业类型永不过期");
Check(AutofillService.RemainingDays(new HomeworkSuggestion
{
    Source = AutofillService.AutoSource, LastSeenAt = DateTime.Now
}, DateTime.Now) == AutofillService.PendingExpiryDays, "剩余过期天数按未收录上限计算");

BoardSettingsState autofillRoundTrip = JsonSerializer.Deserialize<BoardSettingsState>(
    JsonSerializer.Serialize(new BoardSettingsState { Autofill = autofillSettings }))!;
Check(autofillRoundTrip.Autofill.Homework.Isolation == "Global"
    && autofillRoundTrip.Autofill.Subject.Subjects.Count == autofillSettings.Subject.Subjects.Count
    && autofillRoundTrip.Autofill.Homework.Items.Count == autofillSettings.Homework.Items.Count,
    "自动填充设置往返保存");
Check(autofillRoundTrip.Autofill.Subject.Subjects.All(item => !item.RandomColor), "随机配色开关随学科一起保存");
BoardSettingsState legacyAutofill = JsonSerializer.Deserialize<BoardSettingsState>("{}")!;
Check(legacyAutofill.Autofill.Subject.Enabled && !legacyAutofill.Autofill.Homework.Enabled
    && legacyAutofill.Autofill.Subject.MatchLevel == "Normal" && legacyAutofill.Autofill.Homework.RecordLevel == "Normal"
    && legacyAutofill.Autofill.Homework.Items.Count == 0
    && legacyAutofill.Autofill.Subject.Subjects.All(item => !item.RandomColor),
    "旧配置缺少自动填充字段时学科补全默认打开，作业补全保持关闭");
Check(new BoardSettingsState().ShowTileSubjectLabel, "磁贴右下角学科字样默认显示");
Check(!new BoardSettingsState().PauseNoiseWhenUnfocused, "窗口失焦停止监测默认关闭");
// 拼音词库缺失时降级但给出可诊断原因，设置页据此提示。
string missingPinyin = Path.Combine(Path.GetTempPath(), "missing-pinyin-" + Guid.NewGuid().ToString("N") + ".txt");
PinyinIndex missingIndex = new(missingPinyin);
Check(missingIndex.LoadFailed && missingIndex.LoadError is { Length: > 0 } && missingIndex.Count == 0,
    "拼音词库缺失时标记加载失败并保留原因");
Console.WriteLine("PASS: autofill subject library, pinyin matching levels, homework tokenizing, thresholds, isolation, expiry and blocking.");

// 锁定：密码哈希校验、两步验证生效条件、Base32 与 TOTP 时间窗。
var lockState = new LockSettings();
Check(!LockService.IsEnforced(lockState), "未配置密码或两步验证时不锁定");
lockState.Enabled = true;
Check(!LockService.IsEnforced(lockState), "只开总开关不锁定，避免把自己关在门外");
LockService.SetPassword(lockState, "课堂密码123");
Check(lockState.PasswordSalt.Length > 0 && lockState.PasswordHash.Length > 0, "密码只保存盐与哈希");
Check(LockService.IsEnforced(lockState) && LockService.VerifyPassword(lockState, "课堂密码123"), "设置密码并开启总开关后锁定生效");
Check(!LockService.VerifyPassword(lockState, "课堂密码124") && !LockService.VerifyPassword(lockState, "")
    && !LockService.VerifyPassword(lockState, "课堂密码123 "), "错误、空白或带尾随空格的密码不能解锁");
Check(LockService.HashPassword("课堂密码123", lockState.PasswordSalt) == lockState.PasswordHash, "同一密码与盐得到相同哈希");
string firstSalt = lockState.PasswordSalt;
LockService.SetPassword(lockState, "课堂密码123");
Check(lockState.PasswordSalt != firstSalt, "修改密码更换盐，避免哈希比对泄露相同密码");
LockService.ClearPassword(lockState);
Check(!LockService.HasPassword(lockState) && !LockService.IsEnforced(lockState), "删除密码后不再锁定");
lockState.TotpSecret = LockService.CreateTotpSecret();
Check(LockService.IsEnforced(lockState), "绑定验证器后锁定生效");
lockState.Enabled = false;
Check(!LockService.IsEnforced(lockState), "总开关关闭后不锁定");
BoardSettingsState lockRoundTrip = JsonSerializer.Deserialize<BoardSettingsState>(
    JsonSerializer.Serialize(new BoardSettingsState { Lock = lockState }))!;
Check(lockRoundTrip.Lock.TotpSecret == lockState.TotpSecret && !lockRoundTrip.Lock.Enabled
    && lockRoundTrip.Lock.RequireAuthForSettings && !lockRoundTrip.Lock.RequireAuthForEditing,
    "锁定设置与两步验证密钥往返持久化");

// 启动参数：精确匹配开关，--view/--project 按前缀取值，未知取值回退默认。
LaunchArgs emptyArgs = LaunchArgs.Parse([]);
Check(emptyArgs.Windowed is null && emptyArgs.View == LaunchArgs.ViewDisplay && emptyArgs.Project is null,
    "无参数时保持默认全屏、看板视图且不指定项目");
Check(LaunchArgs.Parse(["--silent"]).Silent, "--silent 静默启动");
Check(LaunchArgs.Parse(["--windowed"]).Windowed is true, "--windowed 使用普通窗口启动");
Check(LaunchArgs.Parse(["--fullscreen"]).Windowed is false, "--fullscreen 使用全屏启动");
Check(LaunchArgs.Parse(["--fullscreen", "--windowed"]).Windowed is true
    && LaunchArgs.Parse(["--windowed", "--FULLSCREEN"]).Windowed is false,
    "窗口与全屏同时给出时后面的生效，且大小写不敏感");
Check(LaunchArgs.Parse(["--WINDOWED"]).Windowed is true, "开关匹配大小写不敏感");
Check(LaunchArgs.Parse(["--windowedX", "--windowed=false", "--windowed true"]).Windowed is null,
    "形近开关和带值的 --windowed 不应误命中");
Check(LaunchArgs.Parse(["--view=editor"]).View == LaunchArgs.ViewEditor, "--view=editor 进入编辑模式");
Check(LaunchArgs.Parse(["--view=INK"]).View == LaunchArgs.ViewInk, "--view 取值大小写不敏感");
Check(LaunchArgs.Parse(["--view=settings"]).View == LaunchArgs.ViewSettings, "--view=settings 直接进设置页");
Check(LaunchArgs.Parse(["--view=editorial", "--view=display"]).View == LaunchArgs.ViewDisplay,
    "未知的 --view 取值回退看板视图，不再被前缀误命中");
Check(LaunchArgs.Parse(["--project=数学园地"]).Project == "数学园地", "--project=值 打开指定项目");
Check(LaunchArgs.Parse(["--Project", "数学园地"]).Project == "数学园地", "--project 与值分开写同样支持");
Check(LaunchArgs.Parse(["--project="]).Project is null, "空的 --project= 不产生项目参数");
LaunchArgs combined = LaunchArgs.Parse(["--windowed", "--view=ink", "--project=D:\\课表\\数学.wth"]);
Check(combined.Windowed is true && combined.View == LaunchArgs.ViewInk && combined.Project == "D:\\课表\\数学.wth",
    "多个启动参数可以组合使用");

Check(new BoardSettingsState().SecondLaunchAction == SingleInstanceService.PromptAction, "重复打开默认提示实例重复");
Check(BoardSettingsState.NormalizeSecondLaunchAction("Foreground") == SingleInstanceService.ForegroundAction, "已保存的打开主界面仍然有效");
Check(BoardSettingsState.NormalizeSecondLaunchAction("FullScreen") == SingleInstanceService.FullScreenAction, "已保存的全屏仍然有效");
Check(BoardSettingsState.NormalizeSecondLaunchAction("None") == SingleInstanceService.NoneAction, "已保存的不操作仍然有效");
Check(BoardSettingsState.NormalizeSecondLaunchAction("nope") == SingleInstanceService.PromptAction, "无法识别的重复打开操作回到提示");
Check(SingleInstanceService.ShouldPrompt(SingleInstanceService.PromptAction, LaunchArgs.Parse([])), "提示模式下再次启动先询问");
Check(!SingleInstanceService.ShouldPrompt(SingleInstanceService.ForegroundAction, LaunchArgs.Parse([])), "打开主界面不再询问");
Check(!SingleInstanceService.ShouldPrompt(SingleInstanceService.FullScreenAction, LaunchArgs.Parse([])), "打开并全屏不再询问");
Check(!SingleInstanceService.ShouldPrompt(SingleInstanceService.NoneAction, LaunchArgs.Parse([])), "不执行任何操作不再询问");
Check(!SingleInstanceService.ShouldPrompt(SingleInstanceService.PromptAction, LaunchArgs.Parse(["--project", "语文"])), "带项目参数时不弹重复提示");
Check(!SingleInstanceService.ShouldPrompt(SingleInstanceService.PromptAction, LaunchArgs.Parse(["--view=editor"])), "带视图参数时不弹重复提示");
Check(!SingleInstanceService.ShouldPrompt(SingleInstanceService.PromptAction, LaunchArgs.Parse(["--windowed"])), "带窗口模式参数时不弹重复提示");

string secret = LockService.CreateTotpSecret();
Check(secret.Length >= 32 && secret.All(c => "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".Contains(c)), "密钥使用 Base32 标准字母表");
Check(LockService.Base32Decode(secret).Length == 20, "160 位密钥解码为 20 字节");
Check(LockService.TotpProvisioningUri(secret).StartsWith("otpauth://totp/WorkTiles?secret=" + secret), "otpauth 链接可直接导入验证器");
foreach (byte[] data in new[] { Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 255, 0, 128, 7 }, new byte[] { 1, 2, 3, 4, 5 } })
    Check(LockService.Base32Decode(LockService.Base32Encode(data)).SequenceEqual(data), "Base32 编解码往返无损");
DateTimeOffset moment = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
long totpStep = moment.ToUnixTimeSeconds() / LockService.TotpStepSeconds;
string totpCode = LockService.ComputeTotp(LockService.Base32Decode(secret), totpStep);
Check(totpCode.Length == 6 && totpCode.All(char.IsDigit), "验证码为 6 位数字");
Check(LockService.VerifyTotp(secret, totpCode, moment), "当前时间步的验证码通过");
Check(!LockService.VerifyTotp(secret, totpCode, moment.AddSeconds(LockService.TotpStepSeconds)), "同一验证码在窗口期内不能重放");
string nextTotpCode = LockService.ComputeTotp(LockService.Base32Decode(secret), totpStep + 1);
Check(LockService.VerifyTotp(secret, nextTotpCode, moment.AddSeconds(LockService.TotpStepSeconds)), "下一时间步的新验证码通过");
Check(!LockService.VerifyTotp(secret, nextTotpCode, moment.AddSeconds(LockService.TotpStepSeconds * 3)), "偏差过大不通过");
Check(!LockService.VerifyTotp(secret, "12345", moment) && !LockService.VerifyTotp(secret, "123456x", moment), "位数不对的验证码不通过");
string spacedSecret = LockService.CreateTotpSecret();
string spacedCode = LockService.ComputeTotp(LockService.Base32Decode(spacedSecret), totpStep);
Check(LockService.VerifyTotp(spacedSecret, spacedCode.Insert(3, " "), moment), "验证码里的空格被忽略");
Check(!LockService.VerifyTotp("0", totpCode, moment), "非法 Base32 密钥不通过而不是抛出");
// 背景路径清洗：UNC 与 file 协议不允许进入同步设置，避免 File.Exists 触发 SMB 外联。
Check(!SettingsSchema.IsSafeLocalPath(@"\\evil.test\share\wall.png") && !SettingsSchema.IsSafeLocalPath("file:///C:/wall.png"),
    "UNC 与 file 协议背景路径被拒绝");
Check(SettingsSchema.IsSafeLocalPath(@"C:\wall.png") &&
    SettingsSchema.IsSafeLocalPath("asset:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.png") &&
    SettingsSchema.IsSafeLocalPath("wall.png"), "盘符路径、asset 引用与相对路径允许");
// 桌面端设置清单：每个键都能从默认设置取到，默认值一致且能通过校验；每个设置都登记为同步或本机设置。
JsonObject schemaDefaults = JsonSerializer.SerializeToNode(new BoardSettingsState(), ProjectStore.JsonOptions)!.AsObject();
foreach (SettingDescriptor descriptor in SettingsSchema.All)
{
    Check(SettingsSchema.Get(schemaDefaults, descriptor.Key) is not null, $"设置 {descriptor.Key} 不存在");
    Check(SettingsSchema.Same(SettingsSchema.Get(schemaDefaults, descriptor.Key), descriptor.Default), $"设置 {descriptor.Key} 的默认值与桌面端不一致");
    Check(SettingsSchema.SanitizeValue(descriptor, SettingsSchema.Get(schemaDefaults, descriptor.Key)) is not null, $"设置 {descriptor.Key} 的默认值无法通过校验");
}
void CoverDesktopSettings(JsonObject node, string prefix)
{
    foreach (var (key, value) in node)
    {
        string path = prefix + key;
        if (SettingsSchema.Find(path) is not null || SettingsSchema.DeviceLocalKeys.ContainsKey(path)) continue;
        if (value is JsonObject child) CoverDesktopSettings(child, path + ".");
        else Check(false, $"设置 {path} 既不同步也没有登记为本机设置");
    }
}
CoverDesktopSettings(schemaDefaults, "");
Console.WriteLine("PASS: desktop settings schema defaults and registration.");
Console.WriteLine("PASS: lock password hashing, enforcement conditions, Base32 round trips and TOTP time windows.");

// 数据备份：范围打包、清单读取、跨目录还原与自动备份清理。
string backupRoot = Path.Combine(Path.GetTempPath(), "worktiles-backup-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(backupRoot);
try
{
    string sourceData = Path.Combine(backupRoot, "source");
    Directory.CreateDirectory(sourceData);
    ProjectStore sourceStore = new(sourceData);
    ProjectLibrary library = sourceStore.Load();
    ProjectDocument project = ProjectStore.Create(library, false);
    project.Subjects.Add(new SubjectState
    {
        Name = "数学", Width = 300, Height = 200, X = 10, Y = 20, InkCoordinateVersion = 1,
        AccentHex = "#123456", IsAccentExplicit = true,
        Entries = [new HomeworkState { Content = "完成练习", Attachments = [], FontFallbacks = [] }],
        InkStrokes = []
    });
    string picture = Path.Combine(backupRoot, "attachment.png");
    File.WriteAllBytes(picture, [9, 9, 9]);
    project.Subjects[0].Entries[0].Attachments.Add(new AttachmentState
    {
        Name = "图片", Kind = "图片", Path = sourceStore.CopyAttachment(project.Id, picture)
    });
    library.Settings.InfiniteBoard = true;
    library.Settings.Theme = "Light";
    string wallpaper = Path.Combine(backupRoot, "wall.png");
    File.WriteAllBytes(wallpaper, [1, 2, 3]);
    library.Settings.BoardBackground.ImagePath = await new MediaLibrary(sourceData).ImportAsync(wallpaper, MediaScope.Background);
    sourceStore.Save(library);

    BackupService exporter = new(sourceData);
    string fullArchive = Path.Combine(backupRoot, "manual.wtb");
    exporter.Create(fullArchive, BackupScopes.All, library);
    BackupInfo info = exporter.Read(fullArchive);
    Check(info.Manifest.Version == BackupService.ManifestVersion && info.Manifest.Scopes == BackupScopes.All, "清单记录版本与完整范围");
    Check(info.MediaEntries.Any(entry => entry.StartsWith("backgrounds/")), "背景媒体收进备份");

    string targetData = Path.Combine(backupRoot, "target");
    new BackupService(targetData).Restore(fullArchive);
    ProjectLibrary restoredLibrary = new ProjectStore(targetData).Load();
    Check(restoredLibrary.Projects.Count == 1 && restoredLibrary.Projects[0].Subjects[0].Entries[0].Content == "完成练习", "作业数据完整还原到另一数据目录");
    Check(restoredLibrary.Settings.InfiniteBoard && restoredLibrary.Settings.Theme == "Light", "软件设置完整还原");
    Check(File.Exists(restoredLibrary.Projects[0].Subjects[0].Entries[0].Attachments[0].Path), "图片附件落回本地资源目录");
    Check(File.Exists(restoredLibrary.Settings.BoardBackground.ImagePath), "背景媒体落回本地资源目录并改写引用");

    // 网页壁纸整个项目目录随包走；project.json 曾被按扩展名一刀切跳过，还原后壁纸必坏。
    string webRoot = Path.Combine(sourceData, "web-wallpapers", "demo");
    Directory.CreateDirectory(webRoot);
    File.WriteAllText(Path.Combine(webRoot, "project.json"), """{"type":"web","file":"index.html","title":"演示壁纸"}""");
    File.WriteAllText(Path.Combine(webRoot, "index.html"), "<html><body>壁纸</body></html>");
    library.Settings.BoardBackground.ImagePath = Path.Combine(webRoot, "index.html");
    library.SyncQueue.Add(new SyncOperationState { ProjectId = project.Id, ExpectedRevision = 0, Name = project.Name });
    sourceStore.Save(library);
    string webArchive = Path.Combine(backupRoot, "web.wtb");
    exporter.Create(webArchive, BackupScopes.All, library);
    string webTarget = Path.Combine(backupRoot, "web-target");
    new BackupService(webTarget).Restore(webArchive);
    string restoredWebRoot = Path.Combine(webTarget, "web-wallpapers", "demo");
    Check(File.Exists(Path.Combine(restoredWebRoot, "project.json")) && File.Exists(Path.Combine(restoredWebRoot, "index.html")), "网页壁纸目录完整还原");
    Check(WebWallpaperPackage.Load(Path.Combine(restoredWebRoot, "index.html")).Directory == Path.GetFullPath(restoredWebRoot), "还原后的网页壁纸可正常加载");
    Check(new ProjectStore(webTarget).Load().SyncQueue.Count == 0, "还原不复活备份里的历史待上传操作");

    // 只收作业范围时设置不随包走，还原后保留目标机器现有设置。
    string jobsArchive = Path.Combine(backupRoot, "jobs.wtb");
    exporter.Create(jobsArchive, BackupScopes.Jobs, library);
    Check(exporter.Read(jobsArchive).Manifest.Scopes == BackupScopes.Jobs, "按范围导出只收选中的类别");
    ProjectStore targetStore = new(targetData);
    ProjectLibrary target = targetStore.Load();
    target.Settings.Theme = "Dark";
    target.Settings.InfiniteBoard = false;
    targetStore.Save(target);
    new BackupService(targetData).Restore(jobsArchive);
    ProjectLibrary partial = targetStore.Load();
    Check(partial.Projects[0].Subjects[0].Entries[0].Content == "完成练习" && !partial.Settings.InfiniteBoard && partial.Settings.Theme == "Dark",
        "只含作业的备份还原后保留现有设置");

    // 只在桌面磁贴上使用的图片也属于当前背景，不依赖最近历史。
    string desktopData = Path.Combine(backupRoot, "desktop-source");
    Directory.CreateDirectory(Path.Combine(desktopData, "backgrounds"));
    string desktopOwned = Path.Combine(desktopData, "backgrounds", "desktop-tile.png");
    string desktopPlaylistOwned = Path.Combine(desktopData, "backgrounds", "desktop-playlist.png");
    File.WriteAllBytes(desktopOwned, [4, 5, 6]);
    File.WriteAllBytes(desktopPlaylistOwned, [7, 8, 9]);
    ProjectLibrary desktopLibrary = new ProjectStore(desktopData).Load();
    desktopLibrary.Settings.DesktopTileLookSynced = false;
    desktopLibrary.Settings.DesktopTileLook.Background.ImagePath = desktopOwned;
    desktopLibrary.Settings.DesktopTileLook.Background.Playlist.Add(desktopPlaylistOwned);
    string desktopArchive = Path.Combine(backupRoot, "desktop-look.wtb");
    new BackupService(desktopData).Create(desktopArchive, BackupScopes.CurrentBackground | BackupScopes.Settings, desktopLibrary);
    BackupInfo desktopInfo = new BackupService(desktopData).Read(desktopArchive);
    Check(desktopInfo.MediaEntries.Count == 2
        && desktopInfo.MediaEntries.Any(entry => entry.Contains("desktop-tile", StringComparison.OrdinalIgnoreCase))
        && desktopInfo.MediaEntries.Any(entry => entry.Contains("desktop-playlist", StringComparison.OrdinalIgnoreCase)),
        "只属于桌面磁贴的背景和播放列表打进当前背景");
    string desktopTarget = Path.Combine(backupRoot, "desktop-target");
    new BackupService(desktopTarget).Restore(desktopArchive);
    ProjectLibrary desktopRestored = new ProjectStore(desktopTarget).Load();
    string restoredDesktopImage = desktopRestored.Settings.DesktopTileLook.Background.ImagePath;
    string restoredDesktopPlaylist = desktopRestored.Settings.DesktopTileLook.Background.Playlist.Single();
    Check(File.Exists(restoredDesktopImage)
        && restoredDesktopImage.StartsWith(Path.GetFullPath(desktopTarget), StringComparison.OrdinalIgnoreCase)
        && File.ReadAllBytes(restoredDesktopImage).SequenceEqual(new byte[] { 4, 5, 6 })
        && File.Exists(restoredDesktopPlaylist)
        && restoredDesktopPlaylist.StartsWith(Path.GetFullPath(desktopTarget), StringComparison.OrdinalIgnoreCase)
        && File.ReadAllBytes(restoredDesktopPlaylist).SequenceEqual(new byte[] { 7, 8, 9 }),
        "桌面磁贴背景还原到本地资源目录并改写引用");

    bool refusedEmptyScope = false;
    try { exporter.Create(Path.Combine(backupRoot, "empty.wtb"), BackupScopes.None, library); }
    catch (InvalidDataException) { refusedEmptyScope = true; }
    Check(refusedEmptyScope, "空备份范围被拒绝");

    void WriteArchive(string path, string entryName, string? manifest)
    {
        ProjectStore.AtomicWrite(path, stream =>
        {
            using ZipArchive archive = new(stream, ZipArchiveMode.Create, true);
            if (manifest is not null)
                using (Stream target = archive.CreateEntry("manifest.json").Open())
                    target.Write(System.Text.Encoding.UTF8.GetBytes(manifest));
            if (entryName.Length > 0) archive.CreateEntry(entryName);
        });
    }
    bool rejected = false;
    WriteArchive(Path.Combine(backupRoot, "escape.wtb"), "backgrounds/../evil.txt", "{\"Version\":1,\"Scopes\":1,\"CreatedAt\":\"2026-01-01T00:00:00\"}");
    try { exporter.Read(Path.Combine(backupRoot, "escape.wtb")); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, "备份里的路径穿越条目被拒绝");
    rejected = false;
    WriteArchive(Path.Combine(backupRoot, "loose.wtb"), "evil.txt", "{\"Version\":1,\"Scopes\":1,\"CreatedAt\":\"2026-01-01T00:00:00\"}");
    try { exporter.Read(Path.Combine(backupRoot, "loose.wtb")); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, "备份里的越界条目被拒绝");
    rejected = false;
    WriteArchive(Path.Combine(backupRoot, "nomanifest.wtb"), "backgrounds/x.png", null);
    try { exporter.Read(Path.Combine(backupRoot, "nomanifest.wtb")); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, "缺少清单的备份被拒绝");
    rejected = false;
    WriteArchive(Path.Combine(backupRoot, "future.wtb"), "backgrounds/x.png", "{\"Version\":2,\"Scopes\":1,\"CreatedAt\":\"2026-01-01T00:00:00\"}");
    try { exporter.Read(Path.Combine(backupRoot, "future.wtb")); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, "其他版本的备份被拒绝");

    string autoDirectory = Path.Combine(backupRoot, "auto");
    Directory.CreateDirectory(autoDirectory);
    foreach (int hours in new[] { 5, 4, 3, 2, 1 })
        File.WriteAllText(Path.Combine(autoDirectory, BackupService.AutoBackupFileName(DateTime.Now.AddHours(-hours))), "backup");
    Check(Directory.EnumerateFiles(autoDirectory, "auto-*.wtb").Count() == 5, "自动备份按时间命名，字典序即时间序");
    Check(BackupService.PruneAutoBackups(autoDirectory, 3) == 2 && Directory.EnumerateFiles(autoDirectory, "auto-*.wtb").Count() == 3,
        "超出保留份数时删除最旧的备份");
    Check(BackupService.PruneAutoBackups(autoDirectory, 0) == 0 && Directory.EnumerateFiles(autoDirectory, "auto-*.wtb").Count() == 3,
        "非法保留份数不清理");
    // 兼容更名前的 auto-*.pbk：与新 auto-*.wtb 一起按时间序清理。
    string mixedDirectory = Path.Combine(backupRoot, "mixed");
    Directory.CreateDirectory(mixedDirectory);
    File.WriteAllText(Path.Combine(mixedDirectory, "auto-20260101000000.pbk"), "old");
    File.WriteAllText(Path.Combine(mixedDirectory, "auto-20260102000000.wtb"), "new");
    File.WriteAllText(Path.Combine(mixedDirectory, "auto-20260103000000.wtb"), "newer");
    Check(BackupService.PruneAutoBackups(mixedDirectory, 2) == 1 && !File.Exists(Path.Combine(mixedDirectory, "auto-20260101000000.pbk")),
        "旧 .pbk 自动备份未与新 .wtb 一起清理");
    Check(BackupService.NormalizeIntervalHours(0) == 1 && BackupService.NormalizeIntervalHours(5.5) == 5.5
        && BackupService.NormalizeIntervalHours(double.NaN) == 24 && BackupService.NormalizeIntervalHours(99999) == 24 * 365,
        "自动备份间隔归一化到可用范围");
    DateTime moment2 = new(2026, 9, 24, 12, 0, 0);
    Check(BackupService.IsDue(null, 24, moment2), "从未备份过立即执行");
    Check(!BackupService.IsDue(moment2.AddHours(-23), 24, moment2) && BackupService.IsDue(moment2.AddHours(-24), 24, moment2),
        "到期按上次备份时间与间隔判断");
    Check(BackupService.IsDue(moment2.AddDays(-400), double.NaN, moment2), "非法间隔按 24 小时判断到期");
    string uniqueAutoDirectory = Path.Combine(backupRoot, "auto-unique");
    Directory.CreateDirectory(uniqueAutoDirectory);
    DateTime collision = new(2026, 1, 2, 3, 4, 5);
    string firstAuto = BackupService.UniqueAutoBackupPath(uniqueAutoDirectory, collision);
    File.WriteAllText(firstAuto, "first");
    string secondAuto = BackupService.UniqueAutoBackupPath(uniqueAutoDirectory, collision);
    Check(Path.GetFileName(firstAuto) == "auto-20260102030405.wtb" && Path.GetFileName(secondAuto) == "auto-20260102030405_002.wtb",
        "同一秒的自动备份使用可排序的冲突后缀");
    File.WriteAllText(secondAuto, "second");
    string thirdAuto = BackupService.UniqueAutoBackupPath(uniqueAutoDirectory, collision);
    Check(Path.GetFileName(thirdAuto) == "auto-20260102030405_003.wtb", "冲突后缀连续递增");
    Check(BackupService.PruneAutoBackups(uniqueAutoDirectory, 1) == 1 && File.Exists(secondAuto) && !File.Exists(firstAuto),
        "同秒备份裁剪保留最新的一份");
    // C-L14：只清理超期且无引用的自有媒体副本。
    string mediaCleanupRoot = Path.Combine(backupRoot, "media-cleanup");
    string mediaCleanupDirectory = Path.Combine(mediaCleanupRoot, "backgrounds");
    Directory.CreateDirectory(mediaCleanupDirectory);
    string keptMedia = Path.Combine(mediaCleanupDirectory, "kept.png");
    string staleMedia = Path.Combine(mediaCleanupDirectory, "stale.png");
    File.WriteAllText(keptMedia, "kept");
    File.WriteAllText(staleMedia, "stale");
    DateTime oldMediaTime = DateTime.UtcNow.AddDays(-120);
    File.SetLastWriteTimeUtc(keptMedia, oldMediaTime);
    File.SetLastWriteTimeUtc(staleMedia, oldMediaTime);
    HashSet<string> referencedMedia = new(StringComparer.OrdinalIgnoreCase) { keptMedia };
    int cleanedMedia = new MediaLibrary(mediaCleanupRoot).CleanupUnreferenced(DateTime.UtcNow.AddDays(-90), referencedMedia);
    Check(cleanedMedia == 1 && File.Exists(keptMedia) && !File.Exists(staleMedia), "只清理超期且无引用的自有媒体副本");
    // 便携目录搬移后旧绝对路径失效，但导入副本名唯一；按文件名仍应保护它。
    string movedRoot = Path.Combine(backupRoot, "media-moved");
    string movedDirectory = Path.Combine(movedRoot, "backgrounds");
    Directory.CreateDirectory(movedDirectory);
    string movedMedia = Path.Combine(movedDirectory, "abc123_name.png");
    File.WriteAllText(movedMedia, "moved");
    File.SetLastWriteTimeUtc(movedMedia, oldMediaTime);
    HashSet<string> movedReferences = new(StringComparer.OrdinalIgnoreCase)
        { Path.Combine(Path.GetTempPath(), "old-install", "backgrounds", "abc123_name.png") };
    Check(new MediaLibrary(movedRoot).CleanupUnreferenced(DateTime.UtcNow.AddDays(-90), movedReferences) == 0 && File.Exists(movedMedia),
        "搬目录后同名引用仍能保护媒体副本");
    string desktopCleanupRoot = Path.Combine(backupRoot, "desktop-media-cleanup");
    string desktopCleanupDirectory = Path.Combine(desktopCleanupRoot, "backgrounds");
    Directory.CreateDirectory(desktopCleanupDirectory);
    string desktopImage = Path.Combine(desktopCleanupDirectory, "desktop-image.png");
    string desktopPlaylistItem = Path.Combine(desktopCleanupDirectory, "desktop-playlist.png");
    string desktopUnreferenced = Path.Combine(desktopCleanupDirectory, "desktop-unreferenced.png");
    File.WriteAllText(desktopImage, "image");
    File.WriteAllText(desktopPlaylistItem, "playlist");
    File.WriteAllText(desktopUnreferenced, "gone");
    foreach (string mediaPath in new[] { desktopImage, desktopPlaylistItem, desktopUnreferenced })
        File.SetLastWriteTimeUtc(mediaPath, oldMediaTime);
    BoardSettingsState desktopRefs = new() { DesktopTileLookSynced = false };
    desktopRefs.DesktopTileLook.Background.ImagePath = desktopImage;
    desktopRefs.DesktopTileLook.Background.Playlist.Add(desktopPlaylistItem);
    HashSet<string> desktopReferenced = new(StringComparer.OrdinalIgnoreCase);
    foreach (BackgroundSettings style in desktopRefs.ReferencedBackgrounds())
    {
        if (!string.IsNullOrWhiteSpace(style.ImagePath)) desktopReferenced.Add(Path.GetFullPath(style.ImagePath));
        foreach (string item in style.Playlist)
            if (!string.IsNullOrWhiteSpace(item)) desktopReferenced.Add(Path.GetFullPath(item));
    }
    int removedDesktop = new MediaLibrary(desktopCleanupRoot).CleanupUnreferenced(DateTime.UtcNow.AddDays(-90), desktopReferenced);
    Check(removedDesktop == 1 && File.Exists(desktopImage) && File.Exists(desktopPlaylistItem) && !File.Exists(desktopUnreferenced),
        "桌面磁贴背景和播放列表能保住过期媒体副本");

    // 历史损坏时必须放弃清理，不能把空历史当成“无引用”。
    File.WriteAllText(Path.Combine(movedDirectory, "recent-images.json"), "{broken");
    bool strictHistoryFailed = false;
    try { new MediaLibrary(movedRoot).RecentMediaStrict(); }
    catch (System.Text.Json.JsonException) { strictHistoryFailed = true; }
    Check(strictHistoryFailed, "最近历史损坏时清理必须失败关闭");
}
finally { Directory.Delete(backupRoot, true); }

// 自动保存与数据页设置：开关默认开启，旧配置补全默认值并完整往返。
BoardSettingsState dataDefaults = JsonSerializer.Deserialize<BoardSettingsState>("{}")!;
Check(dataDefaults.AutoSaveEnabled, "旧配置默认开启自动保存");
Check(dataDefaults.Data.JobRetentionDays == 30 && dataDefaults.Data.Backup.Scopes == BackupScopes.All
    && dataDefaults.Data.AutoBackup.IntervalHours == 24 && dataDefaults.Data.AutoBackup.KeepCount == 7
    && dataDefaults.Data.AutoBackup.LastRunAt is null, "旧配置缺少数据字段时使用默认值");
Check(!dataDefaults.Lock.Enabled && dataDefaults.Lock.RequireAuthForSettings && !dataDefaults.Lock.RequireAuthForEditing,
    "旧配置缺少锁定字段时保持未启用");
BoardSettingsState dataRoundTrip = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(new BoardSettingsState
{
    AutoSaveEnabled = false,
    Lock = new LockSettings { Enabled = true, RequireAuthForEditing = true, RequireAuthForSettings = false },
    Data = new DataSettings
    {
        JobRetentionDays = 7,
        Backup = new BackupSettings { Scopes = BackupScopes.Jobs | BackupScopes.Settings },
        AutoBackup = new BackupSettings
        {
            Enabled = true, Directory = "D:\\auto", IntervalHours = 6, KeepCount = 3,
            LastRunAt = new DateTime(2026, 1, 2, 3, 4, 5), Scopes = BackupScopes.CurrentBackground
        }
    }
}))!;
Check(!dataRoundTrip.AutoSaveEnabled, "自动保存开关往返持久化");
Check(dataRoundTrip.Data.JobRetentionDays == 7 && dataRoundTrip.Data.Backup.Scopes == (BackupScopes.Jobs | BackupScopes.Settings),
    "备份范围按位组合往返持久化");
Check(dataRoundTrip.Data.AutoBackup.Enabled && dataRoundTrip.Data.AutoBackup.IntervalHours == 6
    && dataRoundTrip.Data.AutoBackup.KeepCount == 3 && dataRoundTrip.Data.AutoBackup.LastRunAt == new DateTime(2026, 1, 2, 3, 4, 5)
    && dataRoundTrip.Data.AutoBackup.Scopes == BackupScopes.CurrentBackground,
    "自动备份目录、间隔、保留份数与上次备份时间往返持久化");
Check(dataRoundTrip.Lock.Enabled && dataRoundTrip.Lock.RequireAuthForEditing && !dataRoundTrip.Lock.RequireAuthForSettings,
    "锁定开关与验证范围往返持久化");
Check(!dataDefaults.DesktopTilesEnabled && dataDefaults.DesktopTileOrder.Count == 0, "旧配置默认不在桌面显示磁贴");
Check(dataDefaults.DesktopTileLookSynced && dataDefaults.DesktopCommandLookSynced, "旧配置默认与主界面同步桌面磁贴和控制窗外观");
Check(dataDefaults.DesktopTileSizeSynced && dataDefaults.DesktopTileSizes.Count == 0, "旧配置默认与主界面同步桌面磁贴大小");
Check(!dataDefaults.DesktopTileAutoSize, "桌面磁贴默认不按内容自动改大小");
var desktopLook = new BoardSettingsState
{
    TileCornerRadius = 12,
    TileTitleSize = 40,
    ToolbarScale = 1.5,
    DesktopTileLookSynced = false,
    DesktopCommandLookSynced = false
};
desktopLook.DesktopTileLook.CornerRadius = 28;
desktopLook.DesktopTileLook.Background.Color = "#112233";
desktopLook.DesktopTileLook.Background.Playlist.Add("asset:tile.png");
desktopLook.DesktopCommandLook.Scale = 1.8;
desktopLook.DesktopCommandLook.Glass = true;
var desktopLookRestored = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(desktopLook))!;
Check(!desktopLookRestored.DesktopTileLookSynced && desktopLookRestored.DesktopTileLook.CornerRadius == 28
    && desktopLookRestored.DesktopTileLook.Background.Color == "#112233"
    && desktopLookRestored.DesktopTileLook.Background.Playlist.SequenceEqual(["asset:tile.png"]),
    "关闭同步后的桌面磁贴外观往返持久化");
Check(!desktopLookRestored.DesktopCommandLookSynced && desktopLookRestored.DesktopCommandLook.Scale == 1.8
    && desktopLookRestored.DesktopCommandLook.Glass, "关闭同步后的桌面控制窗外观往返持久化");
var syncedLook = new BoardSettingsState { TileCornerRadius = 12, ToolbarScale = 1.5 };
syncedLook.DesktopTileLook.CornerRadius = 28;
syncedLook.DesktopCommandLook.Scale = 1.8;
Check(syncedLook.EffectiveDesktopTileLook().CornerRadius == 12 && syncedLook.EffectiveDesktopCommandLook().Scale == 1.5,
    "同步开启时桌面外观跟随主界面，忽略副本");
syncedLook.DesktopTileLookSynced = false;
syncedLook.DesktopCommandLookSynced = false;
Check(syncedLook.EffectiveDesktopTileLook().CornerRadius == 28 && syncedLook.EffectiveDesktopCommandLook().Scale == 1.8,
    "关闭同步后桌面外观使用副本");
syncedLook.DesktopTileLook.CopyFrom(syncedLook);
Check(syncedLook.DesktopTileLook.CornerRadius == 12, "关闭同步时从主界面抄下当前磁贴外观");
Check(!SettingsSchema.IsSynced("DesktopTileLook") && !SettingsSchema.IsSynced("DesktopCommandLook")
    && SettingsSchema.DeviceLocalKeys.ContainsKey("DesktopTileLookSynced")
    && SettingsSchema.DeviceLocalKeys.ContainsKey("DesktopCommandLook"),
    "桌面外观是本机设置，不进班级同步");
Guid desktopSizeId = Guid.NewGuid();
var desktopSizes = new BoardSettingsState();
desktopSizes.RememberDesktopTileSize("other", desktopSizeId, "语文", 800, 600);
desktopSizes.CaptureDesktopTileSizes("project", [(desktopSizeId, "语文", 430, 320)]);
desktopSizes.DesktopTileSizeSynced = false;
Check(!desktopSizes.DesktopTileSizes.ContainsKey("other")
    && desktopSizes.DesktopTileSizeFor("project", desktopSizeId, "语文", 500, 400) == (430, 320),
    "关闭同步时从主界面抄下当前尺寸，并丢掉其他项目的旧尺寸");
desktopSizes.RememberDesktopTileSize("project", desktopSizeId, "语文", 500, 280);
Check(desktopSizes.DesktopTileSizeFor("project", desktopSizeId, "语文", 430, 320) == (500, 280),
    "关闭同步后桌面改尺寸不读主界面");
Check(!desktopSizes.EnsureDesktopTileSize("project", desktopSizeId, "语文", 100, 100)
    && desktopSizes.DesktopTileSizeFor("project", desktopSizeId, "语文", 430, 320).Width == 500,
    "已有桌面尺寸不会被主界面改动覆盖");
Guid addedId = Guid.NewGuid();
Check(desktopSizes.EnsureDesktopTileSize("project", addedId, "数学", 360, 240)
    && desktopSizes.DesktopTileSizeFor("project", addedId, "数学", 900, 600) == (360, 240),
    "新科目第一次记下当前主界面尺寸，之后不再跟随");
desktopSizes.RenameDesktopTileSize("project", desktopSizeId, "语文", "代数");
Check(desktopSizes.DesktopTileSizes["project"].Single(item => item.Id == desktopSizeId).Name == "代数",
    "改名后桌面尺寸记录跟着改名");
desktopSizes.DesktopTileSizeSynced = true;
Check(desktopSizes.DesktopTileSizeFor("project", desktopSizeId, "代数", 360, 200) == (360, 200),
    "同步开启时桌面大小跟随主界面，忽略本机记录");
var desktopSizeRestored = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(desktopSizes))!;
Check(desktopSizeRestored.DesktopTileSizeSynced
    && desktopSizeRestored.DesktopTileSizes["project"].Single(item => item.Id == desktopSizeId).Width == 500
    && SettingsSchema.DeviceLocalKeys.ContainsKey("DesktopTileSizeSynced")
    && SettingsSchema.DeviceLocalKeys.ContainsKey("DesktopTileSizes")
    && SettingsSchema.DeviceLocalKeys.ContainsKey("DesktopTileAutoSize")
    && !SettingsSchema.IsSynced("DesktopTileSizeSynced")
    && !SettingsSchema.IsSynced("DesktopTileAutoSize"),
    "桌面磁贴独立尺寸往返持久化，且不进班级同步");
Check(dataDefaults.DesktopTilesAutoArrange && dataDefaults.DesktopTilesZoom == 1 && dataDefaults.DesktopTilePlacements.Count == 0,
    "桌面磁贴默认自动排列、原始比例，自由位置为空");
BoardSettingsState desktopRoundTrip = JsonSerializer.Deserialize<BoardSettingsState>(JsonSerializer.Serialize(new BoardSettingsState
{
    DesktopTilesEnabled = true,
    DesktopTileOrder = new Dictionary<string, List<string>> { ["project"] = ["语文", "数学"] }
}))!;
Check(desktopRoundTrip.DesktopTilesEnabled && desktopRoundTrip.DesktopTileOrder["project"].SequenceEqual(["语文", "数学"]),
    "桌面磁贴开关和按项目保存的顺序往返持久化");
Check((BackupScopes.All | BackupScopes.Jobs).Sanitize() == BackupScopes.All && ((BackupScopes)255).Sanitize() == BackupScopes.All,
    "备份范围只保留合法位");
Console.WriteLine("PASS: backup pack/restore boundaries, auto-backup pruning and auto-save/data-page persistence.");

var desktopArea = new DesktopWorkArea(0, 0, 1000, 120);
var desktopSlots = DesktopTileLayout.Arrange([(100, 50), (160, 50), (80, 40)], desktopArea);
Check(desktopSlots.Count == 3, "每个磁贴都有一个槽位");
Check(desktopSlots[0].X == 900 && desktopSlots[0].Y == 0 && desktopSlots[0].Width == 100 && desktopSlots[0].Height == 50,
    "第一块贴在工作区右上角");
Check(desktopSlots[1].X == 840 && desktopSlots[1].Y == 62 && desktopSlots[1].Width == 160,
    "同一列向下排，并且按各自宽度右对齐");
Check(desktopSlots[2].X == 808 && desktopSlots[2].Y == 0 && desktopSlots[2].Width == 80 && desktopSlots[2].Height == 40,
    "右列下块更宽时，窄磁贴靠进上块左侧的空隙，而不是按整列宽度再左移");
var spaced = DesktopTileLayout.Arrange([(80, 30), (80, 30)], new DesktopWorkArea(0, 0, 400, 200), 20);
Check(spaced[0].X == 320 && spaced[0].Y == 0 && spaced[1].X == 320 && spaced[1].Y == 50,
    "自动排列的间隔使用调用方传入的值");
var clamped = DesktopTileLayout.Arrange([(40, 250), (40, 30)], new DesktopWorkArea(10, 20, 300, 100));
Check(clamped[0].X == 270 && clamped[0].Y == 20 && clamped[0].Height == 100 && clamped[0].Width == 40,
    "高于工作区的磁贴把槽位高度收到工作区高度");
Check(clamped[1].X == 218 && clamped[1].Y == 20 && clamped[1].Height == 30,
    "被夹短的磁贴占满一列后，下一块换到左边");
Check(DesktopTileLayout.Arrange([], desktopArea).Count == 0, "没有磁贴时不产生槽位");

List<string> merged = DesktopTileLayout.MergeOrder(["语文", "已删除", "数学"], ["数学", "英语", "语文"]);
Check(merged.SequenceEqual(["语文", "数学", "英语"]), "已保存的顺序保留还在的科目，新科目接在末尾");
Check(DesktopTileLayout.MergeOrder(["数学", "数学"], ["数学"]).SequenceEqual(["数学"]), "同名科目按出现次数对应，多出来的保存项丢掉");
Check(ClockFormat.MainText(new DateTime(2026, 11, 15, 9, 8, 7), false, ClockFormat.Corner) == "09:08", "关闭秒数时只显示时和分");
Check(ClockFormat.MainText(new DateTime(2026, 11, 15, 9, 8, 7), true, ClockFormat.Large) == "09:08:07", "大数字把秒写进主时间");
Check(ClockFormat.ShowCornerSeconds(true, ClockFormat.Corner) && !ClockFormat.ShowCornerSeconds(true, ClockFormat.Large) && !ClockFormat.ShowCornerSeconds(false, ClockFormat.Corner), "右上角小数字只在显示秒且不是大数字时出现");
Check(LayoutMetrics.FormatArrangementGap(24, 48, true) == "0.5 格" && LayoutMetrics.FormatArrangementGap(48, 48, true) == "1 格", "吸附到网格时间隔按半格显示");
Check(LayoutMetrics.FormatArrangementGap(24, 48, false) == "24 px", "未吸附时仍显示像素");
Check(LayoutMetrics.GridTooDense(4000, 4000, 32) && !LayoutMetrics.GridTooDense(800, 600, 48), "一次要画的格子太多时不显示网格");
var zoom = VideoPlacement.Place(1920, 1080, 1600, 400, "Zoom");
Check(zoom.Width >= 1600 - .01 && zoom.Height >= 400 - .01 && zoom.Y < 0 && Math.Abs(zoom.X) < .01, "视频缩放铺满区域并居中裁掉上下");
var fit = VideoPlacement.Place(1920, 1080, 800, 800, "Fit");
Check(fit.Width <= 800 + .01 && fit.Height < 800 && fit.Y > 0 && Math.Abs(fit.X) < .01, "视频适应完整显示，上下留边给背景色");
var stretched = VideoPlacement.Place(1920, 1080, 300, 300, "Stretch");
Check(stretched.X == 0 && stretched.Y == 0 && stretched.Width == 300 && stretched.Height == 300, "视频拉伸铺满整个区域");
Check(ToolbarChrome.CornerRadius(0, 120, 48) == 0, "圆角 0 是直角");
Check(ToolbarChrome.CornerRadius(20, 80, 40) == 20 && ToolbarChrome.CornerRadius(20, 200, 100) == 50, "圆角 20 在任何尺寸都是短边一半的胶囊");
Check(Math.Abs(ToolbarChrome.CornerRadius(10, 80, 40) / 40 - ToolbarChrome.CornerRadius(10, 200, 100) / 100) < 0.001, "同一档位的圆角比例不随控制窗大小变化");
Check(ToolbarChrome.CornerRadius(60, 40, 40) == 20 && ToolbarChrome.NormalizeRoundness(60) == 20, "超过 20 的旧数值按胶囊处理");
Check(MenuBarPolicy.ShowChrome(false, false) == false, "预览关闭时查看模式不显示菜单栏");
Check(MenuBarPolicy.ShowChrome(false, true) && MenuBarPolicy.ShowChrome(true, false), "编辑模式或打开预览显示时保留菜单栏");
Check(!MenuBarPolicy.ShowCommands(false, false) && !MenuBarPolicy.ShowCommands(true, true) && MenuBarPolicy.ShowCommands(true, false),
    "项目和文件菜单在菜单栏可见且不在设置页、班级页时显示");
Check(IslandScroll.Slot(200, 400) == 202, "放得下的浮岛多留两个像素，避免滚动条凭空出现");
Check(IslandScroll.Slot(200, 201) == 201, "可用空间不够多留时槽位不超过可用空间");
Check(!IslandScroll.Clipped(200, IslandScroll.Slot(200, 400)), "放得下时不显示滚动条");
Check(IslandScroll.Slot(200, 120) == 120 && IslandScroll.Clipped(200, 120), "放不下时收窄到可用空间并允许滚动");
Check(IslandScroll.Slot(double.NaN, 80) == 80 && IslandScroll.Slot(40, double.PositiveInfinity) == 42, "无效尺寸按放得下或没有空间处理");
Check(DesktopTileLayout.MergeOrder(null, ["英语", "数学"]).SequenceEqual(["英语", "数学"]), "没有保存过顺序时沿用当前科目顺序");
List<string> desktopNames = ["语文", "数学", "英语"];
Check(DesktopTileLayout.RenameAt(desktopNames, 1, "数学", "代数") && desktopNames.SequenceEqual(["语文", "代数", "英语"]),
    "改名只替换该位置上的旧名字");
Check(!DesktopTileLayout.RenameAt(desktopNames, 0, "数学", "几何") && desktopNames[0] == "语文", "位置上的名字对不上时不改顺序");
Check(!DesktopTileLayout.RenameAt(desktopNames, 5, "英语", "外语"), "越界的改名不做任何事");

var column = new DesktopWorkArea(0, 0, 500, 400);
DesktopTileSlot[] columnSlots = [new(0, 0, 100, 80), new(0, 0, 100, 80), new(0, 0, 100, 80)];
Check(SameLine(DesktopTileLayout.InsertionGuide(columnSlots, 2, 450, 40, column, 12), 0, 400, 0, 500, 0),
    "光标靠近最上面一块的上沿时，插入线贴着这一列的上沿");
Check(SameLine(DesktopTileLayout.InsertionGuide(columnSlots, 1, 450, 120, column, 12), 1, 400, 86, 500, 86),
    "光标在磁贴上半部分时，插入线取上方那条交界");
Check(SameLine(DesktopTileLayout.InsertionGuide(columnSlots, 0, 450, 160, column, 12), 1, 400, 178, 500, 178),
    "光标在磁贴下半部分时，插入线取下方那条交界");
Check(SameLine(DesktopTileLayout.InsertionGuide(columnSlots, 0, 450, 250, column, 12), 2, 400, 270, 500, 270),
    "光标靠近最下面一块的下沿时，插入线画在它下方");
Check(SameLine(DesktopTileLayout.InsertionGuide(columnSlots, 0, 450, 100, column, 12), 1, 400, 86, 500, 86),
    "拖到下一块的上半部分时占住这一块，插入线仍取上方交界");
var row = new DesktopWorkArea(0, 0, 400, 80);
DesktopTileSlot[] rowSlots = [new(0, 0, 100, 60), new(0, 0, 100, 60)];
Check(SameLine(DesktopTileLayout.InsertionGuide(rowSlots, 1, 238, 20, row, 12), 1, 188, 0, 288, 0),
    "光标更靠近上沿时，并排的磁贴也取上面那条线");
Check(SameLine(DesktopTileLayout.InsertionGuide(rowSlots, 0, 238, 20, row, 12), 1, 188, 0, 288, 0),
    "拖到左侧那块的上半部分时占住这一块，插入线仍取上方交界");
Check(SameLine(DesktopTileLayout.InsertionGuide(rowSlots, 1, 238, 50, row, 12), 1, 188, 66, 288, 66),
    "光标更靠近下沿时，并排的磁贴取下面那条线");
Check(SameLine(DesktopTileLayout.InsertionGuide(desktopSlots, 1, 900, 80, desktopArea), 1, 840, 56, 1000, 56),
    "右上角往下排时，插回原位的线画在上下两块的间隔正中");
var columnPlaced = DesktopTileLayout.Arrange([(100, 80), (100, 80), (100, 80)], column, 12);
Check(DesktopTileLayout.InsertionGuide(columnSlots, 0, columnPlaced[0].X + 50, columnPlaced[0].Y + 54, column, 12) is { Index: 0 },
    "标题光标还在原槽里时，按点计算的下标仍是原位");
Check(DesktopTileLayout.InsertionGuideForTile(columnSlots, 0, columnPlaced[0].X, columnPlaced[0].Y + 50, columnPlaced[0].Width, columnPlaced[0].Height, column, 12) is { Index: 1 },
    "窗口大部分压住下一块时占住这一块，即使标题光标还在原槽");
Check(DesktopTileLayout.InsertionGuideForTile(columnSlots, 0, columnPlaced[0].X, columnPlaced[0].Y + 10, columnPlaced[0].Width, columnPlaced[0].Height, column, 12) is { Index: 0 },
    "窗口只离开原槽一点时保持原序号");
var rowPlaced = DesktopTileLayout.Arrange([(100, 60), (100, 60)], row, 12);
Check(DesktopTileLayout.InsertionGuideForTile(rowSlots, 0, rowPlaced[0].X - rowPlaced[0].Width * 0.7, rowPlaced[0].Y, rowPlaced[0].Width, rowPlaced[0].Height, row, 12) is { Index: 1 },
    "窗口大部分压住左侧那块时占住这一块");
Check(DesktopTileLayout.InsertionGuideForTile(rowSlots, 0, rowPlaced[0].X - 10, rowPlaced[0].Y, rowPlaced[0].Width, rowPlaced[0].Height, row, 12) is { Index: 0 },
    "窗口只向左挪一点时保持原序号");
Check(DesktopTileLayout.InsertionGuide([columnSlots[0]], 0, 10, 10, column, 12) is null, "只有一块时没有插入位置");
Check(DesktopTileLayout.InsertionGuide(columnSlots, -1, 450, 40, column, 12) is null, "拖动下标无效时不给插入线");
Check(DesktopTileLayout.InsertionGuide(columnSlots, 1, double.NaN, 40, column, 12) is null, "光标坐标无效时不给插入线");
Console.WriteLine("PASS: desktop tiles pack toward the top-right, honor the requested gap, and keep an independent order.");

// ---- 组件点按 / 拖动状态机 ----
// 触控没有悬停：点按要留下选中框，轻触时的细微滑动不能被当成拖动。
var tapGesture = new WidgetPressGesture();
tapGesture.BeginFromPointer(fromTouch: true);
Check(!tapGesture.TrackDrag(2, 3, out _, out _), "轻触时的细微位移不算拖动，组件不跟着挪");
Check(tapGesture.EndPress(), "触控点按后应保持选中框");
Check(!tapGesture.WasDragged, "点按不该被记成手动摆放，也不该写盘");

// 鼠标点按不改变选中状态：悬停本身已经给了反馈。
var mouseTap = new WidgetPressGesture();
mouseTap.BeginFromPointer(fromTouch: false);
Check(!mouseTap.TrackDrag(1, 1, out _, out _) && !mouseTap.EndPress(),
    "鼠标点按不额外保留选中框，悬停已经足够");

// 跨过阈值才开始拖动，并把之前累计的位移一次补上，位置不丢。
var dragGesture = new WidgetPressGesture();
dragGesture.BeginFromPointer(fromTouch: true);
Check(!dragGesture.TrackDrag(3, 4, out _, out _), "阈值以内的位移先攒着");
Check(dragGesture.TrackDrag(4, 4, out double firstX, out double firstY) && Math.Abs(firstX - 7) < .01 && Math.Abs(firstY - 8) < .01,
    "跨过阈值时一次补上累计位移，拖动仍然跟手");
Check(dragGesture.TrackDrag(5, -2, out double nextX, out double nextY) && Math.Abs(nextX - 5) < .01 && Math.Abs(nextY + 2) < .01,
    "开始拖动后每一步都直接生效");
Check(dragGesture.WasDragged && !dragGesture.EndPress(), "真正拖动过就写盘，且不再按点按处理");

// 阈值取对角线长度：单向刚好到阈值也算拖动，单向差一点不算。
var diagonal = new WidgetPressGesture();
diagonal.BeginFromPointer(fromTouch: true);
Check(diagonal.TrackDrag(WidgetPressGesture.TapMovementThreshold, 0, out _, out _), "单向刚好达到阈值即视为拖动");
var underThreshold = new WidgetPressGesture();
underThreshold.BeginFromPointer(fromTouch: true);
Check(!underThreshold.TrackDrag(WidgetPressGesture.TapMovementThreshold - .5, 0, out _, out _), "差一点不到阈值仍按点按处理");

// 没按下就松开（Thumb 已接管指针的情况）不应误判成点按。
var stray = new WidgetPressGesture();
Check(!stray.EndPress(), "没有按下的松开不产生选中框");
Console.WriteLine("PASS: widget press gestures separate taps from drags for touch and mouse.");

static bool SameLine(DesktopInsertionGuide? guide, int index, double x1, double y1, double x2, double y2) =>
    guide is { } line && line.Index == index
    && Math.Abs(line.X1 - x1) < 0.01 && Math.Abs(line.Y1 - y1) < 0.01
    && Math.Abs(line.X2 - x2) < 0.01 && Math.Abs(line.Y2 - y2) < 0.01;
