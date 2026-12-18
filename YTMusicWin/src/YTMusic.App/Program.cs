using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace YTMusic.App;

/// XAML 없이 시작하는 진입점 (XAML이 있으면 컴파일러가 만들어 주는 Main과 같은 내용).
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            // await 뒤에 UI 스레드로 돌아오게
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
