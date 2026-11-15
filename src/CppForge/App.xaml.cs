using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace CppForge;

public partial class App : Application
{
    void App_Startup(object sender, StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show("发生未处理的错误：\n" + ex.Exception.Message, "铸码 C++", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        var w = new MainWindow(e.Args);
        MainWindow = w;
        w.Show();
    }

    /// <summary>切换深色/浅色配色。</summary>
    public static void ApplyTheme(string theme)
    {
        var dicts = Current.Resources.MergedDictionaries;
        var src = new Uri($"pack://application:,,,/CppForge;component/Themes/{(theme == "Light" ? "Light" : "Dark")}.xaml");
        dicts[0] = new ResourceDictionary { Source = src };
        foreach (Window w in Current.Windows) TitleBar.Apply(w, theme != "Light");
    }
}

/// <summary>Windows 10/11 深色标题栏。</summary>
public static class TitleBar
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(Window w, bool dark)
    {
        try
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(h, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(h, 19, ref v, sizeof(int));
        }
        catch { }
    }

    /// <summary>窗口创建时自动应用当前主题的标题栏。</summary>
    public static void Hook(Window w, Func<bool> isDark) => w.SourceInitialized += (_, _) => Apply(w, isDark());
}
