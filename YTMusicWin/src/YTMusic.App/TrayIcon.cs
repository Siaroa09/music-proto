using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using YTMusic.Core;
// Windows.System 전체를 들이면 DispatcherQueue 이름이 Microsoft.UI.Dispatching과 겹친다
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace YTMusic.App;

/// <summary>
/// 알림 영역(트레이) 아이콘 (Mac 메뉴 막대 미니 플레이어 대신).
/// - 마우스를 올리면 "Music Proto — 제목 · 아티스트".
/// - 누르면 아이콘 위에 작은 플레이어 창: 아트·제목, 진행 막대, 이전·재생·다음, 볼륨, 집중 모드·앱 열기·설정. 다른 곳을 누르거나 Esc면 닫힌다.
/// - 두 번 누르면 앱을 연다. 오른쪽 클릭은 Windows 기본 메뉴 (재생 조절, 잠자기 타이머, 집중 모드, 열기, 설정, 종료).
/// 아이콘 메시지를 받는 숨은 창은 Win32로 직접 만든다. WinUI 창에는 창 프로시저를 끼울 자리가 없다.
/// </summary>
public static class TrayIcon
{
    private const uint IconId = 1;
    private const uint CallbackMessage = Native.WM_APP + 1;
    private const string WindowClass = "MusicProto.TrayIconWindow";

    /// 네이티브 쪽이 이 함수 포인터를 계속 쓰므로 GC가 치우지 않게 static readonly로 붙들어 둔다 (null로 만들지 않는다).
    private static readonly Native.WndProc WindowProcedure = WndProc;
    /// 창 클래스는 프로세스에 한 번만 등록한다 (설정에서 껐다 켜도 "이미 있음" 오류가 나지 않게)
    private static bool _classRegistered;
    private static uint _taskbarCreatedMessage;

    private static PlayerController? _player;
    private static Action? _showMainWindow;
    private static Action? _toggleFocus;
    private static Action? _openSettings;
    private static DispatcherQueue? _dispatcher;

    private static IntPtr _hwnd;
    private static IntPtr _icon;
    /// LoadImageW로 읽은 아이콘만 DestroyIcon한다 (LoadIcon의 기본 아이콘은 시스템 것이라 지우면 안 된다)
    private static bool _ownsIcon;
    private static bool _added;
    private static string _tip = "";
    private static QueueTrack? _tipTrack;

    /// 두 번 누름 뒤에 따라오는 NIN_SELECT를 이 시각까지 무시한다
    private static long _ignoreSelectUntil;

    private static MiniPlayerWindow? _popup;
    private static long _popupClosedAt;

    /// <summary>메인 창이 만들어질 때 UI 스레드에서 부른다. 설정(트레이 아이콘 켜기)이 바뀌면 알아서 넣고 뺀다.</summary>
    public static void Install(PlayerController player, Action showMainWindow, Action toggleFocus, Action openSettings)
    {
        Uninstall();
        _player = player;
        _showMainWindow = showMainWindow;
        _toggleFocus = toggleFocus;
        _openSettings = openSettings;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        AppSettings.Changed += OnSettingChanged;
        Apply();
    }

    /// <summary>메인 창이 닫힐 때 부른다. 아이콘을 지우지 않고 끝나면 포인터를 올릴 때까지 유령 아이콘이 남는다.</summary>
    public static void Uninstall()
    {
        AppSettings.Changed -= OnSettingChanged;
        Remove();
        _player = null;
        _showMainWindow = null;
        _toggleFocus = null;
        _openSettings = null;
        _dispatcher = null;
    }

    private static void OnSettingChanged(string key)
    {
        if (key != "trayIcon") return;
        if (_dispatcher is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(() => OnSettingChanged(key));
            return;
        }
        Apply();
    }

    private static void Apply()
    {
        if (_player == null) return;
        if (AppSettings.TrayIcon) Add();
        else Remove();
    }

    // MARK: 아이콘 넣고 빼기

    private static void Add()
    {
        if (_hwnd != IntPtr.Zero || _player == null || _dispatcher == null) return;
        var instance = Native.GetModuleHandleW(null);
        if (!RegisterClass(instance)) return;
        // 탐색기가 다시 시작되면 모든 최상위 창에 이 메시지를 보낸다. 그때 아이콘을 다시 넣는다.
        _taskbarCreatedMessage = Native.RegisterWindowMessageW("TaskbarCreated");

        // 메시지 전용 창(HWND_MESSAGE)은 쓰지 않는다: 방송 메시지를 받지 못해서 "TaskbarCreated"를 놓치고,
        // 메뉴 전에 SetForegroundWindow도 제대로 되지 않는다. 그래서 보이지 않는 최상위 도구 창(WinForms NotifyIcon과 같은 방식)을 쓴다.
        // UI 스레드에서 만들므로 이 창의 메시지는 WinUI가 돌리는 UI 스레드 메시지 루프가 꺼내 WndProc를 부른다 → WndProc도 UI 스레드에서 돈다.
        _hwnd = Native.CreateWindowExW(
            (uint)ShellInterop.WS_EX_TOOLWINDOW, WindowClass, "Music Proto", Native.WS_POPUP,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            Debug.WriteLine($"트레이 아이콘 창을 만들지 못했어요: {Marshal.GetLastWin32Error()}");
            return;
        }
        // 관리자 권한으로 실행됐을 때도 탐색기(보통 권한)가 보내는 메시지를 받게
        if (_taskbarCreatedMessage != 0) Native.ChangeWindowMessageFilterEx(_hwnd, _taskbarCreatedMessage, Native.MSGFLT_ALLOW, IntPtr.Zero);

        LoadIcon();
        _tipTrack = _player.Current;
        _tip = TipText(_tipTrack);
        AddIcon();
        _player.Changed += OnPlayerChanged;
    }

    private static void Remove()
    {
        if (_player != null) _player.Changed -= OnPlayerChanged;
        _popup?.CloseNow();
        _popup = null;
        if (_hwnd != IntPtr.Zero)
        {
            DeleteIcon();
            Native.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_ownsIcon && _icon != IntPtr.Zero) Native.DestroyIcon(_icon);
        _icon = IntPtr.Zero;
        _ownsIcon = false;
        _tipTrack = null;
    }

    private static bool RegisterClass(IntPtr instance)
    {
        if (_classRegistered) return true;
        var windowClass = new Native.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WindowProcedure),
            hInstance = instance,
            lpszClassName = WindowClass,
        };
        if (Native.RegisterClassExW(ref windowClass) == 0 && Marshal.GetLastWin32Error() != Native.ERROR_CLASS_ALREADY_EXISTS)
        {
            Debug.WriteLine($"트레이 아이콘 창 클래스를 등록하지 못했어요: {Marshal.GetLastWin32Error()}");
            return false;
        }
        _classRegistered = true;
        return true;
    }

    /// 앱 아이콘(exe 옆 Assets\MusicProto.ico)을 작은 아이콘 크기(16 × 화면 배율)로. 없으면 Windows 기본 앱 아이콘.
    private static void LoadIcon()
    {
        if (_icon != IntPtr.Zero) return;
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "MusicProto.ico");
        var dpi = ShellInterop.GetDpiForSystem();
        var size = (int)Math.Round(16 * (dpi > 0 ? dpi : 96) / 96.0);
        if (File.Exists(path))
        {
            _icon = Native.LoadImageW(IntPtr.Zero, path, Native.IMAGE_ICON, size, size, Native.LR_LOADFROMFILE);
            _ownsIcon = _icon != IntPtr.Zero;
        }
        if (_icon == IntPtr.Zero) _icon = Native.LoadIconW(IntPtr.Zero, Native.IDI_APPLICATION);
    }

    private static Native.NOTIFYICONDATAW IconData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<Native.NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = IconId,
        uFlags = flags,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private static void AddIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        // NIF_SHOWTIP: 버전 4에서는 이걸 넣어야 기본 풍선 도움말(마우스를 올렸을 때 글)이 나온다
        var data = IconData(Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP | Native.NIF_SHOWTIP);
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = _tip;
        // 탐색기가 다시 시작된 직후 등에 이미 있다고 하면 고쳐 쓴다
        _added = Native.Shell_NotifyIconW(Native.NIM_ADD, ref data) || Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref data);
        if (!_added)
        {
            // 탐색기가 아직 없으면 실패한다. 탐색기가 뜨면 "TaskbarCreated"가 와서 다시 넣는다.
            Debug.WriteLine("트레이 아이콘을 넣지 못했어요");
            return;
        }
        // 버전 4: lParam 아래 16비트가 사건(NIN_SELECT, WM_CONTEXTMENU…), wParam이 화면 좌표
        data.uTimeoutOrVersion = Native.NOTIFYICON_VERSION_4;
        Native.Shell_NotifyIconW(Native.NIM_SETVERSION, ref data);
    }

    private static void DeleteIcon()
    {
        if (!_added) return;
        var data = IconData(0);
        Native.Shell_NotifyIconW(Native.NIM_DELETE, ref data);
        _added = false;
    }

    // MARK: 재생 상태 → 도움말 글

    private static void OnPlayerChanged()
    {
        if (_dispatcher is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(OnPlayerChanged);
            return;
        }
        // 1초에 네 번쯤 온다. 곡이 바뀌었을 때만 글을 다시 만들고, 글이 바뀌었을 때만 탐색기에 보낸다.
        var track = _player?.Current;
        if (_hwnd == IntPtr.Zero || ReferenceEquals(track, _tipTrack)) return;
        _tipTrack = track;
        var tip = TipText(track);
        if (tip == _tip) return;
        _tip = tip;
        if (!_added) return;
        var data = IconData(Native.NIF_TIP | Native.NIF_SHOWTIP);
        data.szTip = tip;
        Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref data);
    }

    /// "Music Proto — 제목 · 아티스트" (도움말 칸은 127자까지)
    private static string TipText(QueueTrack? track)
    {
        if (track == null) return "Music Proto";
        var text = string.IsNullOrEmpty(track.Artist)
            ? $"Music Proto — {track.Title}"
            : $"Music Proto — {track.Title} · {track.Artist}";
        if (text.Length <= 127) return text;
        // 이모지 같은 서로게이트 쌍을 반으로 자르지 않게
        var cut = char.IsHighSurrogate(text[125]) ? 125 : 126;
        return text[..cut] + "…";
    }

    // MARK: 아이콘 메시지

    /// 숨은 창의 창 프로시저. 예외가 네이티브 쪽으로 넘어가면 앱이 죽으므로 모두 여기서 잡는다.
    private static IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == CallbackMessage)
            {
                OnIconMessage(wParam, lParam);
                return IntPtr.Zero;
            }
            if (message == _taskbarCreatedMessage && _taskbarCreatedMessage != 0 && hwnd == _hwnd)
            {
                // 탐색기가 다시 시작됐다: 아이콘이 사라졌으니 다시 넣는다
                _added = false;
                AddIcon();
                return IntPtr.Zero;
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine($"트레이 아이콘 메시지 처리 중 오류: {error}");
        }
        return Native.DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private static void OnIconMessage(IntPtr wParam, IntPtr lParam)
    {
        // 버전 4: lParam 아래 16비트 = 사건, wParam = 기준 좌표 (x 아래 16비트, y 위 16비트, 여러 화면이면 음수도 된다)
        var kind = (uint)(lParam.ToInt64() & 0xFFFF);
        var packed = wParam.ToInt64();
        var point = new PointInt32((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
        switch (kind)
        {
            // 창을 만들거나 앞으로 가져오는 일은 창 프로시저 안에서 하지 않고 한 박자 뒤(같은 UI 스레드)로 미룬다.
            // 마우스로 한 번 누름. WM_LBUTTONUP 뒤에 따로 오므로 WM_LBUTTONUP은 보지 않는다 (둘 다 보면 열렸다 바로 닫힌다).
            case Native.NIN_SELECT:
                _dispatcher?.TryEnqueue(() => OnSelect(point));
                break;
            // 키보드로 고름 (Win+B → 화살표 → Enter/Space). Enter는 두 번 올 수 있어서 열기만 한다.
            case Native.NIN_KEYSELECT:
                _dispatcher?.TryEnqueue(() =>
                {
                    if (_popup == null) OpenPopup(point);
                });
                break;
            case Native.WM_LBUTTONDBLCLK:
                // 시각은 여기서 바로 적는다: 두 번째 누름의 NIN_SELECT가 미뤄 둔 OnDoubleClick보다 먼저 처리될 수 있다
                _ignoreSelectUntil = Environment.TickCount64 + Native.GetDoubleClickTime();
                _dispatcher?.TryEnqueue(OnDoubleClick);
                break;
            case Native.WM_CONTEXTMENU:
                ShowMenu(point);
                break;
        }
    }

    /// 한 번 누름: 작은 플레이어를 바로 연다. 기다렸다 열면(두 번 누름 구별) 탐색기가 준 "앞으로 나올 권한"이 그사이 사라질 수 있고,
    /// 활성이 되지 못한 창은 비활성 알림도 받지 못해 닫히지 않는다. 두 번 누르면 첫 누름에 열린 창이 닫히고 앱이 열린다.
    private static void OnSelect(PointInt32 point)
    {
        if (Environment.TickCount64 < _ignoreSelectUntil) return;
        if (_popup != null)
        {
            _popup.RequestClose();
            return;
        }
        // 열린 창이 있을 때 아이콘을 누르면, 아이콘을 누르는 순간 창이 비활성이 되어 먼저 닫힌다. 그 누름으로 다시 열지 않는다.
        if (Environment.TickCount64 - _popupClosedAt < 400) return;
        OpenPopup(point);
    }

    private static void OnDoubleClick()
    {
        _popup?.RequestClose();
        _showMainWindow?.Invoke();
    }

    private static void OpenPopup(PointInt32 clickPoint)
    {
        if (_player == null || _popup != null || _hwnd == IntPtr.Zero) return;
        try
        {
            _popup = new MiniPlayerWindow(
                _player,
                () => _showMainWindow?.Invoke(),
                () => _toggleFocus?.Invoke(),
                () => _openSettings?.Invoke(),
                IconCenter() ?? clickPoint,
                OnPopupClosed);
        }
        catch (Exception error)
        {
            // 작은 플레이어를 못 띄우면 앱이라도 연다
            Debug.WriteLine($"트레이 미니 플레이어를 띄우지 못했어요: {error}");
            _popup = null;
            _showMainWindow?.Invoke();
        }
    }

    private static void OnPopupClosed(MiniPlayerWindow window)
    {
        if (_popup == window) _popup = null;
        _popupClosedAt = Environment.TickCount64;
    }

    /// 아이콘 가운데 (실제 화소). 숨은 아이콘(넘침 영역)이면 못 구할 수 있다.
    private static PointInt32? IconCenter()
    {
        var identifier = new Native.NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<Native.NOTIFYICONIDENTIFIER>(),
            hWnd = _hwnd,
            uID = IconId,
        };
        if (Native.Shell_NotifyIconGetRect(ref identifier, out var rect) != 0 || rect.Width <= 0 || rect.Height <= 0) return null;
        return new PointInt32((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
    }

    // MARK: 오른쪽 클릭 메뉴

    private enum Command
    {
        None = 0,
        PlayPause = 1,
        Next = 2,
        Previous = 3,
        Focus = 10,
        Open = 11,
        Settings = 12,
        SleepOff = 20,
        SleepAtTrackEnd = 21,
        Quit = 30,
        /// 잠자기 타이머 n분 = SleepMinutes + n
        SleepMinutes = 1000,
    }

    private static readonly (string Title, int Minutes)[] SleepChoices =
        [("15분", 15), ("30분", 30), ("45분", 45), ("1시간", 60), ("1시간 30분", 90), ("2시간", 120)];

    /// Windows 기본 메뉴. 트레이 메뉴의 정해진 순서: 숨은 창을 앞으로 → TrackPopupMenuEx → WM_NULL 보내기.
    /// (앞으로 가져오지 않으면 메뉴 밖을 눌러도 메뉴가 닫히지 않고, WM_NULL을 보내지 않으면 두 번째 메뉴가 바로 닫힌다.)
    private static void ShowMenu(PointInt32 point)
    {
        if (_player is not { } player || _hwnd == IntPtr.Zero) return;
        _popup?.RequestClose();
        var menu = Native.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        Command command;
        try
        {
            var hasTrack = player.Current != null;
            Append(menu, Command.PlayPause, player.IsPlaying ? "일시정지" : "재생", hasTrack);
            Append(menu, Command.Next, "다음 곡", player.HasNext);
            Append(menu, Command.Previous, "이전 곡", hasTrack);
            Native.AppendMenuW(menu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
            AppendSleepMenu(menu, player, hasTrack);
            Native.AppendMenuW(menu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Append(menu, Command.Focus, "집중 모드");
            Append(menu, Command.Open, "Music Proto 열기");
            Append(menu, Command.Settings, "설정…");
            Native.AppendMenuW(menu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Append(menu, Command.Quit, "종료");

            ShellInterop.SetForegroundWindow(_hwnd);
            var alignment = Native.GetSystemMetrics(Native.SM_MENUDROPALIGNMENT) != 0 ? Native.TPM_RIGHTALIGN : Native.TPM_LEFTALIGN;
            // TPM_RETURNCMD: 고른 항목 번호를 바로 돌려받는다 (WM_COMMAND로 돌아오지 않는다)
            command = (Command)Native.TrackPopupMenuEx(
                menu, Native.TPM_RETURNCMD | Native.TPM_NONOTIFY | Native.TPM_RIGHTBUTTON | Native.TPM_BOTTOMALIGN | alignment,
                point.X, point.Y, _hwnd, IntPtr.Zero);
            Native.PostMessageW(_hwnd, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            // 하위 메뉴(잠자기 타이머)도 같이 지워진다
            Native.DestroyMenu(menu);
        }
        if (command == Command.None) return;
        // 이 함수는 UI 스레드의 WndProc 안에서 불린다 (위 Add의 설명). 명령은 창 프로시저가 끝난 뒤에 돌도록 큐에 넣는다.
        // 그래야 "종료"가 아이콘 창을 지울 때 아직 그 창의 메시지를 처리하는 중이 아니다.
        Debug.Assert(_dispatcher?.HasThreadAccess != false, "트레이 아이콘 창 프로시저는 UI 스레드에서 돌아야 한다");
        _dispatcher?.TryEnqueue(() => Run(command));
    }

    private static void Append(IntPtr menu, Command command, string title, bool enabled = true) =>
        Native.AppendMenuW(menu, Native.MF_STRING | (enabled ? 0 : Native.MF_GRAYED), (UIntPtr)(uint)command, title);

    /// 잠자기 타이머 ▸ (메인 창 계정 메뉴와 같은 고르기)
    private static void AppendSleepMenu(IntPtr menu, PlayerController player, bool hasTrack)
    {
        var sleep = Native.CreatePopupMenu();
        if (sleep == IntPtr.Zero) return;
        foreach (var (choice, minutes) in SleepChoices)
        {
            Native.AppendMenuW(sleep, Native.MF_STRING, (UIntPtr)(uint)(Command.SleepMinutes + minutes), choice);
        }
        var trackEndFlags = Native.MF_STRING | (player.SleepsAtTrackEnd ? Native.MF_CHECKED : 0) | (hasTrack ? 0 : Native.MF_GRAYED);
        Native.AppendMenuW(sleep, trackEndFlags, (UIntPtr)(uint)Command.SleepAtTrackEnd, "지금 곡이 끝나면");
        if (player.IsSleepTimerActive)
        {
            Native.AppendMenuW(sleep, Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Native.AppendMenuW(sleep, Native.MF_STRING, (UIntPtr)(uint)Command.SleepOff, "끄기");
        }
        var title = player.SleepTimerEnd is { } end
            ? $"잠자기 타이머 ({Math.Max(1, (int)Math.Ceiling((end - DateTimeOffset.Now).TotalMinutes))}분 남음)"
            : player.SleepsAtTrackEnd ? "잠자기 타이머 (지금 곡이 끝나면)" : "잠자기 타이머";
        Native.AppendMenuW(menu, Native.MF_POPUP, (UIntPtr)(ulong)sleep.ToInt64(), title);
    }

    private static void Run(Command command)
    {
        if (_player is not { } player) return;
        switch (command)
        {
            case Command.PlayPause: player.TogglePlayPause(); break;
            case Command.Next: player.Next(); break;
            case Command.Previous: player.Previous(); break;
            case Command.Focus: _toggleFocus?.Invoke(); break;
            case Command.Open: _showMainWindow?.Invoke(); break;
            case Command.Settings: _openSettings?.Invoke(); break;
            case Command.SleepOff: player.CancelSleepTimer(); break;
            case Command.SleepAtTrackEnd: player.SetSleepAtTrackEnd(); break;
            case Command.Quit: Quit(); break;
            case > Command.SleepMinutes: player.SetSleepTimer((int)(command - Command.SleepMinutes)); break;
        }
    }

    /// 종료: 아이콘을 지우고(안 지우면 유령 아이콘), 기다리던 설정 저장을 마친 뒤 앱을 끝낸다.
    /// Application.Exit()는 창의 Closed를 부르지 않을 수 있어서 메인 창이 닫힐 때 하는 일(설정 저장·작업 표시줄 플레이어 닫기)을 여기서 먼저 한다.
    private static void Quit()
    {
        Uninstall();
        TaskbarPlayer.Uninstall();
        AppSettings.Flush();
        Application.Current.Exit();
    }

    // MARK: 작은 플레이어 창

    /// <summary>
    /// 아이콘을 누르면 뜨는 작은 플레이어 (Mac MenuBarPlayerView). 300 폭, 아이콘 바로 위(작업 표시줄 쪽)에 붙는다.
    /// 앞으로 오는 창이라 다른 곳을 누르면 비활성이 되고, 그때 닫힌다. Esc로도 닫힌다.
    /// 플라이아웃·메뉴는 넣지 않았다: 따로 뜨는 팝업 창이 활성을 가져가면 이 창이 비활성이 되어 같이 닫힌다.
    /// </summary>
    private sealed class MiniPlayerWindow : Window
    {
        private const double PopupWidth = 300;
        private const double Inset = 16;
        /// 줄 높이를 정해 두고 창 높이를 미리 안다 (띄우기 전에 크기를 정해야 깜빡이지 않는다)
        private static readonly double[] RowHeights = [56, 12, 32, 16, 6, 40, 10, 32, 10, 1, 8, 32];
        private static readonly double PopupHeight = RowHeights.Sum() + Inset * 2;
        /// 창이 아이콘·작업 표시줄과 떨어지는 틈 (Windows 11 알림 영역 플라이아웃과 비슷하게)
        private const double ScreenGap = 12;
        private const string OpenAppGlyph = Glyph.OpenApp;

        private readonly PlayerController _player;
        private readonly Action<MiniPlayerWindow> _onClosed;
        private readonly IntPtr _hwnd;
        private readonly DispatcherQueueTimer _ticker;
        private readonly Grid _root;
        private readonly Border _art = new()
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(6),
            Background = Theme.Raised,
        };
        private readonly TextBlock _title = Ui.Text("", 13, FontWeights.SemiBold, maxLines: 2);
        private readonly TextBlock _artist = Ui.Text("", 12, FontWeights.Normal, Theme.TextSecondary);
        private readonly Slider _seek = new()
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 0.1,
            SmallChange = 5,
            LargeChange = 15,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _elapsed = Ui.Text("0:00", 11, FontWeights.Medium, Theme.TextTertiary);
        private readonly TextBlock _total = Ui.Text("0:00", 11, FontWeights.Medium, Theme.TextTertiary);
        private readonly Button _previous;
        private readonly Button _playPause;
        private readonly FrameworkElement _playIcon = Ui.Icon(Glyph.Play, 16, Theme.Black(1));
        private readonly Button _next;
        private readonly FrameworkElement _nextIcon = Ui.Icon(Glyph.Next, 36 * 0.4);
        private readonly Slider _volume = new()
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly Button _focusButton;
        private Button? _openButton;

        private bool _closing;
        private bool _closed;
        private bool _updatingSeek;
        private bool _draggingSeek;
        private bool _updatingVolume;
        private bool _hasShownTrack;
        private string? _shownVideoId;
        private bool? _shownPlaying;
        private bool? _shownHasNext;

        public MiniPlayerWindow(PlayerController player, Action showMainWindow, Action toggleFocus, Action openSettings,
            PointInt32 anchor, Action<MiniPlayerWindow> onClosed)
        {
            _player = player;
            _onClosed = onClosed;
            Title = "Music Proto 미니 플레이어";
            _hwnd = ShellInterop.MakeFloatingPanel(this, activates: true);
            // 열려 있는 동안은 늘 활성 창이라 기본 아크릴로 충분하다
            var backdrop = ShellInterop.TryCreateAcrylic();
            if (backdrop != null) SystemBackdrop = backdrop;

            _previous = Ui.CircleButton(Glyph.Previous, "이전 곡", 36, player.Previous);
            // 흐리게 할 아이콘은 직접 만들어 넣는다 (Ui.CircleButton 속 내용에 기대지 않게)
            _next = Ui.CircleButton(Glyph.Next, "다음 곡", 36, player.Next);
            _next.Content = _nextIcon;
            _next.Resources["ButtonBackgroundDisabled"] = Theme.Transparent;
            _playPause = Ui.CircleButton(Glyph.Play, "재생", 40, player.TogglePlayPause);
            _focusButton = FooterButton(Glyph.FullScreen, "집중 모드", toggleFocus);

            _root = new Grid
            {
                RequestedTheme = ElementTheme.Dark,
                Background = backdrop != null ? Theme.Black(0.25) : Theme.Panel,
                Padding = new Thickness(Inset),
            };
            foreach (var height in RowHeights) _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
            AddRow(BuildNowPlaying(), 0);
            AddRow(BuildSeek(), 2);
            AddRow(BuildTimes(), 3);
            AddRow(BuildControls(), 5);
            AddRow(BuildVolume(), 7);
            AddRow(new Border { Background = Theme.Divider }, 9);
            AddRow(BuildFooter(showMainWindow, openSettings), 11);
            Content = _root;

            var escape = new KeyboardAccelerator { Key = VirtualKey.Escape, Modifiers = VirtualKeyModifiers.None };
            escape.Invoked += (_, e) =>
            {
                e.Handled = true;
                RequestClose();
            };
            _root.KeyboardAccelerators.Add(escape);
            // 키보드로 바로 쓸 수 있게 (Space·Enter = 재생/일시정지, Tab으로 다른 단추, Esc = 닫기).
            // 곡이 없어 재생 단추가 꺼져 있으면 "앱 열기"에 포커스를 둔다 (포커스가 창 안에 있어야 Esc가 먹는다).
            _root.Loaded += (_, _) =>
            {
                if (!_playPause.Focus(FocusState.Programmatic)) _openButton?.Focus(FocusState.Programmatic);
            };

            _ticker = DispatcherQueue.CreateTimer();
            _ticker.Interval = TimeSpan.FromMilliseconds(250);
            _ticker.IsRepeating = true;
            _ticker.Tick += (_, _) =>
            {
                if (!_closed && _player.IsPlaying) UpdateProgress();
            };

            player.Changed += OnPlayerChanged;
            Activated += OnActivated;
            Closed += OnClosed;
            Update();

            Place(anchor);
            Activate();
            // 아이콘을 누르면 탐색기가 우리 프로세스에 앞으로 나올 권한을 준다. Activate가 앞으로 가져오지 못했을 때를 위해 한 번 더.
            if (ShellInterop.GetForegroundWindow() != _hwnd) ShellInterop.SetForegroundWindow(_hwnd);
            _ticker.Start();
        }

        private void AddRow(FrameworkElement element, int row)
        {
            Grid.SetRow(element, row);
            _root.Children.Add(element);
        }

        // MARK: 짜기

        private Grid BuildNowPlaying()
        {
            var titles = new StackPanel
            {
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _title, _artist },
            };
            var grid = new Grid
            {
                ColumnSpacing = 12,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
            };
            grid.Children.Add(_art);
            Grid.SetColumn(titles, 1);
            grid.Children.Add(titles);
            return grid;
        }

        /// 진행 막대: 끄는 동안은 시간만 바꾸고, 놓을 때 그 자리로 옮긴다 (재생 막대·집중 모드와 같은 방식)
        private Slider BuildSeek()
        {
            Whiten(_seek);
            AutomationProperties.SetName(_seek, "재생 위치");
            _seek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _draggingSeek = true), true);
            _seek.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
            {
                _draggingSeek = false;
                _player.Seek(_seek.Value);
            }), true);
            _seek.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => _draggingSeek = false), true);
            _seek.ValueChanged += (_, e) =>
            {
                if (_updatingSeek) return;
                _elapsed.Text = Ui.Clock(e.NewValue);
                if (!_draggingSeek) _player.Seek(e.NewValue); // 키보드로 옮길 때
            };
            return _seek;
        }

        private Grid BuildTimes()
        {
            var grid = new Grid();
            _elapsed.HorizontalAlignment = HorizontalAlignment.Left;
            _total.HorizontalAlignment = HorizontalAlignment.Right;
            grid.Children.Add(_elapsed);
            grid.Children.Add(_total);
            return grid;
        }

        private StackPanel BuildControls()
        {
            // 재생 단추: 흰 원 + 검은 아이콘 (Mac 메뉴 막대 플레이어와 같다)
            _playPause.Background = Theme.TextPrimary;
            _playPause.Resources["ButtonBackgroundPointerOver"] = Theme.White(0.88);
            _playPause.Resources["ButtonBackgroundPressed"] = Theme.White(0.72);
            _playPause.Resources["ButtonBackgroundDisabled"] = Theme.White(0.35);
            _playIcon.HorizontalAlignment = HorizontalAlignment.Center;
            _playIcon.VerticalAlignment = VerticalAlignment.Center;
            _playPause.Content = _playIcon;
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _previous, _playPause, _next },
            };
            foreach (var button in panel.Children.OfType<Button>()) button.VerticalAlignment = VerticalAlignment.Center;
            return panel;
        }

        private Grid BuildVolume()
        {
            Whiten(_volume);
            AutomationProperties.SetName(_volume, "볼륨");
            _volume.Value = _player.Volume * 100;
            _volume.ValueChanged += (_, e) =>
            {
                if (_updatingVolume) return;
                _player.SetVolume(e.NewValue / 100);
            };
            var low = Ui.Icon(Symbols.SpeakerFill, 12, Theme.TextTertiary);
            var high = Ui.Icon(Symbols.SpeakerWave3Fill, 12, Theme.TextTertiary);
            low.VerticalAlignment = VerticalAlignment.Center;
            high.VerticalAlignment = VerticalAlignment.Center;
            var grid = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            grid.Children.Add(low);
            Grid.SetColumn(_volume, 1);
            grid.Children.Add(_volume);
            Grid.SetColumn(high, 2);
            grid.Children.Add(high);
            return grid;
        }

        private Grid BuildFooter(Action showMainWindow, Action openSettings)
        {
            var grid = new Grid
            {
                ColumnSpacing = 4,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
            };
            var open = FooterButton(OpenAppGlyph, "앱 열기", showMainWindow);
            _openButton = open;
            var settings = FooterButton(Glyph.Settings, "설정", openSettings);
            grid.Children.Add(_focusButton);
            Grid.SetColumn(open, 1);
            grid.Children.Add(open);
            Grid.SetColumn(settings, 2);
            grid.Children.Add(settings);
            return grid;
        }

        /// 아래 줄 단추 (아이콘 + 글). 다른 창을 연 뒤 이 창을 닫는다:
        /// 먼저 닫으면 Windows가 엉뚱한 창을 앞으로 가져오고, 우리 앱은 앞으로 나올 권한을 잃을 수 있다.
        private Button FooterButton(string glyph, string label, Action action)
        {
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        Ui.Icon(glyph, 13, Theme.TextSecondary),
                        Ui.Text(label, 12, FontWeights.Medium, Theme.TextSecondary),
                    },
                },
                Background = Theme.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) =>
            {
                action();
                RequestClose();
            };
            return button;
        }

        private static void Whiten(Slider slider)
        {
            foreach (var key in new[]
            {
                "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
            })
            {
                slider.Resources[key] = Theme.TextPrimary;
            }
            slider.Resources["SliderTrackFill"] = Theme.White(0.2);
            slider.Resources["SliderTrackFillPointerOver"] = Theme.White(0.28);
            slider.Resources["SliderTrackFillPressed"] = Theme.White(0.28);
        }

        // MARK: 자리

        /// 아이콘 위 (작업 표시줄이 아래면 그 바로 위, 위면 바로 아래, 옆이면 그 옆). 아이콘 가운데에 맞추고 작업 영역 안으로 밀어 넣는다.
        private void Place(PointInt32 anchor)
        {
            var scale = MonitorScale(anchor);
            var width = (int)Math.Round(PopupWidth * scale);
            var height = (int)Math.Round(PopupHeight * scale);
            var gap = (int)Math.Round(ScreenGap * scale);
            RectInt32 work;
            try
            {
                work = DisplayArea.GetFromPoint(anchor, DisplayAreaFallback.Nearest).WorkArea;
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                work = new RectInt32(anchor.X - width, anchor.Y - height, width * 2, height * 2);
            }
            var right = work.X + work.Width;
            var bottom = work.Y + work.Height;

            var x = anchor.X - width / 2;
            // 작업 영역 밖(작업 표시줄 위)을 누른 경우가 보통이다. 안쪽(넘침 영역의 아이콘 등)이면 아래쪽에 붙인다.
            var y = anchor.Y < work.Y ? work.Y + gap : bottom - gap - height;
            if (anchor.X >= right) x = right - gap - width;
            else if (anchor.X < work.X) x = work.X + gap;
            if (anchor.X >= right || anchor.X < work.X) y = anchor.Y - height / 2;

            x = Math.Clamp(x, work.X + gap, Math.Max(work.X + gap, right - gap - width));
            y = Math.Clamp(y, work.Y + gap, Math.Max(work.Y + gap, bottom - gap - height));
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }

        private static double MonitorScale(PointInt32 point)
        {
            var monitor = Native.MonitorFromPoint(new ShellInterop.POINT { X = point.X, Y = point.Y }, ShellInterop.MONITOR_DEFAULTTONEAREST);
            try
            {
                if (monitor != IntPtr.Zero && Native.GetDpiForMonitor(monitor, Native.MDT_EFFECTIVE_DPI, out var dpi, out _) == 0 && dpi > 0)
                {
                    return dpi / 96.0;
                }
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            {
            }
            var system = ShellInterop.GetDpiForSystem();
            return system > 0 ? system / 96.0 : 1;
        }

        // MARK: 재생 상태

        private void OnPlayerChanged()
        {
            if (_closed) return;
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(OnPlayerChanged);
                return;
            }
            Update();
        }

        /// 바뀐 것만 다시 그린다 (player.Changed는 1초에 네 번쯤 온다)
        private void Update()
        {
            var track = _player.Current;
            if (!_hasShownTrack || track?.VideoId != _shownVideoId) ShowTrack(track);

            var playing = _player.IsPlaying;
            if (playing != _shownPlaying)
            {
                _shownPlaying = playing;
                Ui.SetIcon(_playIcon, playing ? Glyph.Pause : Glyph.Play);
                // 재생 삼각형은 살짝 오른쪽에 둬야 가운데로 보인다
                _playIcon.Margin = new Thickness(playing ? 0 : 2, 0, 0, 0);
                var label = playing ? "일시정지" : "재생";
                ToolTipService.SetToolTip(_playPause, label);
                AutomationProperties.SetName(_playPause, label);
            }
            var hasNext = _player.HasNext;
            if (hasNext != _shownHasNext)
            {
                _shownHasNext = hasNext;
                _next.IsEnabled = hasNext;
                _nextIcon.Opacity = hasNext ? 1 : 0.35;
            }
            UpdateProgress();
            SyncVolume();
        }

        private void ShowTrack(QueueTrack? track)
        {
            _hasShownTrack = true;
            _shownVideoId = track?.VideoId;
            _art.Background = track?.ThumbnailUrl is Uri url
                ? Ui.Art(JsonPath.Resized(url, 240), 56, 56, 6).Background
                : Theme.Raised;
            _title.Text = track?.Title ?? "재생 중인 곡이 없어요";
            _artist.Text = track?.Artist ?? "앱에서 곡을 고르면 여기서도 조절할 수 있어요.";
            _artist.MaxLines = track == null ? 2 : 1;
            _artist.TextWrapping = track == null ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap;
            var hasTrack = track != null;
            _seek.IsEnabled = hasTrack;
            _previous.IsEnabled = hasTrack;
            _playPause.IsEnabled = hasTrack;
            _focusButton.IsEnabled = hasTrack;
            ToolTipService.SetToolTip(_title, track == null ? null : $"{track.Title}\n{track.Artist}");
        }

        private void UpdateProgress()
        {
            if (_closed || _draggingSeek) return;
            var duration = _player.Duration;
            var time = Math.Max(0, _player.EstimatedTime());
            if (duration > 0) time = Math.Min(time, duration);
            _updatingSeek = true;
            var maximum = Math.Max(duration, 1);
            if (_seek.Maximum != maximum) _seek.Maximum = maximum;
            _seek.Value = time;
            _updatingSeek = false;
            _elapsed.Text = Ui.Clock(time);
            _total.Text = Ui.Clock(duration);
        }

        /// 볼륨 막대를 지금 볼륨에 맞춘다. 0–100 막대가 정수로 맞춰지며 다시 볼륨을 쓰지 않게 막는다.
        private void SyncVolume()
        {
            var target = _player.Volume * 100;
            if (Math.Abs(_volume.Value - target) < 0.51) return;
            _updatingVolume = true;
            _volume.Value = target;
            _updatingVolume = false;
        }

        // MARK: 닫기

        private void OnActivated(object sender, WindowActivatedEventArgs args)
        {
            // 다른 곳을 누르면 (작업 표시줄의 아이콘 포함) 닫는다
            if (args.WindowActivationState == WindowActivationState.Deactivated) RequestClose();
        }

        /// 이벤트 처리 중(단추 Click, Activated)에 창을 바로 닫지 않고 한 박자 뒤에 닫는다.
        public void RequestClose()
        {
            if (_closing || _closed) return;
            _closing = true;
            DispatcherQueue.TryEnqueue(CloseNow);
        }

        /// 트레이 아이콘을 지울 때 (설정에서 끔, 앱 종료)
        public void CloseNow()
        {
            if (_closed) return;
            Close();
        }

        private void OnClosed(object sender, WindowEventArgs args)
        {
            if (_closed) return;
            _closed = true;
            _ticker.Stop();
            _player.Changed -= OnPlayerChanged;
            _onClosed(this);
        }
    }

    // MARK: Win32

    /// 트레이 아이콘에만 쓰는 Win32 선언 (64비트 구조체 크기: NOTIFYICONDATAW 976, WNDCLASSEXW 80, NOTIFYICONIDENTIFIER 40)
    private static class Native
    {
        public const uint WM_NULL = 0x0000;
        public const uint WM_CONTEXTMENU = 0x007B;
        public const uint WM_LBUTTONDBLCLK = 0x0203;
        public const uint WM_USER = 0x0400;
        public const uint WM_APP = 0x8000;
        public const uint NIN_SELECT = WM_USER + 0;
        public const uint NIN_KEYSELECT = NIN_SELECT | 0x1;

        public const uint NIM_ADD = 0x0;
        public const uint NIM_MODIFY = 0x1;
        public const uint NIM_DELETE = 0x2;
        public const uint NIM_SETVERSION = 0x4;
        public const uint NIF_MESSAGE = 0x01;
        public const uint NIF_ICON = 0x02;
        public const uint NIF_TIP = 0x04;
        public const uint NIF_SHOWTIP = 0x80;
        public const uint NOTIFYICON_VERSION_4 = 4;

        public const uint WS_POPUP = 0x80000000;
        public const int ERROR_CLASS_ALREADY_EXISTS = 1410;
        public const uint MSGFLT_ALLOW = 1;
        public const uint IMAGE_ICON = 1;
        public const uint LR_LOADFROMFILE = 0x10;
        public static readonly IntPtr IDI_APPLICATION = new(32512);

        public const uint MF_STRING = 0x0000;
        public const uint MF_GRAYED = 0x0001;
        public const uint MF_CHECKED = 0x0008;
        public const uint MF_POPUP = 0x0010;
        public const uint MF_SEPARATOR = 0x0800;
        public const uint TPM_LEFTALIGN = 0x0000;
        public const uint TPM_RIGHTALIGN = 0x0008;
        public const uint TPM_BOTTOMALIGN = 0x0020;
        public const uint TPM_RIGHTBUTTON = 0x0002;
        public const uint TPM_NONOTIFY = 0x0080;
        public const uint TPM_RETURNCMD = 0x0100;
        public const int SM_MENUDROPALIGNMENT = 40;
        public const int MDT_EFFECTIVE_DPI = 0;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            /// uTimeout과 uVersion의 공용체
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NOTIFYICONIDENTIFIER
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public Guid guidItem;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("shell32.dll")]
        public static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out ShellInterop.RECT iconLocation);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll")]
        public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

        /// TPM_RETURNCMD를 주면 BOOL 대신 고른 항목 번호(없으면 0)를 돌려준다
        [DllImport("user32.dll", SetLastError = true)]
        public static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(ShellInterop.POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    }
}
