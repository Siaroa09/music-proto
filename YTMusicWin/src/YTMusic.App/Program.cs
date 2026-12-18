using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace YTMusic.App;

/// XAML 없이 시작하는 진입점 (XAML이 있으면 컴파일러가 만들어 주는 Main과 같은 내용).
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // 자동 업데이트(Velopack): 맨 먼저 불러야 한다. 설치·업데이트·제거 때 Velopack이 이 exe를 특별한 인자로 부르면
        // 여기서 처리하고 끝나고, 받아 둔 새 버전이 있으면 적용한 뒤 새 버전으로 다시 켠다.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Fatal("처리 못 한 오류", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("기다리지 않은 작업의 오류", e.Exception);
            e.SetObserved();
        };
        try
        {
            Velopack.VelopackApp.Build().SetAutoApplyOnStartup(true).Run();
        }
        catch (Exception error)
        {
            // 업데이트 준비가 실패해도 앱은 켠다
            CrashLog.Write("자동 업데이트 준비", error);
        }
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(callbackParams =>
            {
                try
                {
                    // await 뒤에 UI 스레드로 돌아오게
                    var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    _ = new App();
                }
                catch (Exception error)
                {
                    CrashLog.Fatal("앱 시작", error);
                }
            });
        }
        catch (Exception error)
        {
            CrashLog.Fatal("앱 시작", error);
            return 1;
        }
        return 0;
    }
}
