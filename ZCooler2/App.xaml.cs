using System;
using System.Threading;
using System.Windows;
namespace ZCooler;
public partial class App : Application
{
    EventWaitHandle? activate;
    RegisteredWaitHandle? listener;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            bool review=Array.Exists(e.Args,a=>a=="--check-ui");
            if(!review)
            {
                activate=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\ZCooler2.Show",out bool first);
                if(!first){activate.Set();Shutdown();return;}
            }
            var window=new MainWindow(review);
            MainWindow=window;
            if(review){window.CheckUi();return;}
            listener=ThreadPool.RegisterWaitForSingleObject(activate!,(_,_)=>Dispatcher.BeginInvoke(window.Restore),null,-1,false);
            window.Launch(Array.Exists(e.Args,a=>a.Equals("/minimized",StringComparison.OrdinalIgnoreCase)));
        }
        catch(Exception ex)
        {
            if(Array.Exists(e.Args,a=>a=="--check-ui"))throw;
            MessageBox.Show(ex.Message,"ZCooler 启动失败",MessageBoxButton.OK,MessageBoxImage.Error);Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e){listener?.Unregister(null);activate?.Dispose();base.OnExit(e);}
}
