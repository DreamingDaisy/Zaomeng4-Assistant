using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DreamAssistant.Desktop;

/// <summary>Fit WPF device-independent units to the monitor hosting each window.</summary>
internal static class WindowSizing
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds, Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    internal static Rect LogicalArea(Rect pixels, DpiScale dpi) =>
        new(pixels.X/dpi.DpiScaleX, pixels.Y/dpi.DpiScaleY,
            Math.Floor(pixels.Width/dpi.DpiScaleX), Math.Floor(pixels.Height/dpi.DpiScaleY));

    internal static Rect Area(Window? window)
    {
        if (window is MainWindow { PreviewWorkArea: { } preview }) return preview;
        if (window!=null && PresentationSource.FromVisual(window) is HwndSource source)
        {
            var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(source.Handle,2),ref info))
            {
                var r=info.Work;
                if (r.Right>r.Left && r.Bottom>r.Top)
                    return LogicalArea(new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top),VisualTreeHelper.GetDpi(window));
            }
        }
        return SystemParameters.WorkArea;
    }

    // Keep a small resize margin, leaving the taskbar and system insets untouched.
    internal static Size Limits(Rect area) =>
        new(Math.Max(1,area.Width-16), Math.Max(1,area.Height-16));

    internal static Size Fit(Size requested, Size minimum, Rect area)
    {
        var available=Limits(area);
        return new(Math.Min(available.Width,Math.Max(minimum.Width,requested.Width)),
                   Math.Min(available.Height,Math.Max(minimum.Height,requested.Height)));
    }

    internal sealed record Preference(double Width,double Height,bool Maximized);
    internal static Preference? Read(string? path)
    {
        if (path==null) return null;
        try
        {
            if (new FileInfo(path).Length>1024) return null;
            var data=JsonSerializer.Deserialize<Preference>(File.ReadAllBytes(path));
            return data is { Width: >=320 and <=16384, Height: >=240 and <=16384 } ? data : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void Save(string path, Preference value)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(value));
            File.Move(temp,path,true);
        }
        catch (Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            // Window preferences are optional. They never participate in workspace recovery.
            try { File.Delete(temp); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Attach(Window win, string? preferencePath=null)
    {
        var settings=Read(preferencePath);
        var desired=new Size(settings?.Width??win.Width,settings?.Height??win.Height);
        var minimum=new Size(win.MinWidth,win.MinHeight);
        bool maximize=settings?.Maximized==true, closed=false, pending=false;
        Rect previous=Rect.Empty;
        Size fitted=Size.Empty;
        bool applying=false;

        void RememberResize()
        {
            if (applying || win.WindowState!=WindowState.Normal || fitted.IsEmpty) return;
            // Track each axis independently. Returning to the initial size is itself a resize.
            // A dimension only clipped by FitNow retains the user's larger preference.
            if (Math.Abs(win.Width-fitted.Width)>1) fitted.Width=desired.Width=win.Width;
            if (Math.Abs(win.Height-fitted.Height)>1) fitted.Height=desired.Height=win.Height;
        }
        void FitNow(bool initial)
        {
            var area=Area(win);
            if (area==previous && !initial) return;
            RememberResize();
            previous=area;
            var limit=Limits(area);
            applying=true;
            try
            {
                win.MinWidth=Math.Min(minimum.Width,limit.Width);
                win.MinHeight=Math.Min(minimum.Height,limit.Height);
                if (win.WindowState!=WindowState.Normal) return;
                fitted=Fit(desired,minimum,area);
                win.Width=fitted.Width;
                win.Height=fitted.Height;
            }
            finally { applying=false; }
            if (initial && maximize) win.WindowState=WindowState.Maximized;
            if (!initial && double.IsFinite(win.Left) && double.IsFinite(win.Top))
            {
                win.Left=Math.Clamp(win.Left,area.Left,Math.Max(area.Left,area.Right-win.Width));
                win.Top=Math.Clamp(win.Top,area.Top,Math.Max(area.Top,area.Bottom-win.Height));
            }
        }
        void Schedule()
        {
            if(closed || pending || !win.IsLoaded) return;
            pending=true;
            win.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
            {
                pending=false;
                if(!closed) FitNow(false);
            }));
        }
        void WorkAreaChanged(object? sender,PropertyChangedEventArgs args)
        { if (args.PropertyName==nameof(SystemParameters.WorkArea)) Schedule(); }
        win.SourceInitialized+=(_,_)=>FitNow(true);
        win.Loaded+=(_,_)=>
        {
            SystemParameters.StaticPropertyChanged+=WorkAreaChanged;
            previous=Rect.Empty;
            Schedule();
        };
        win.SizeChanged+=(_,_)=>{ if(win.IsLoaded && !closed) RememberResize(); };
        win.LocationChanged+=(_,_)=>Schedule();
        win.DpiChanged+=(_,_)=>Schedule();
        win.StateChanged+=(_,_)=>
        {
            if(win.WindowState!=WindowState.Minimized) maximize=win.WindowState==WindowState.Maximized;
            if(win.WindowState==WindowState.Normal) { previous=Rect.Empty; Schedule(); }
        };
        win.Closed+=(_,_)=>
        {
            closed=true;
            SystemParameters.StaticPropertyChanged-=WorkAreaChanged;
            if(preferencePath==null) return;
            RememberResize();
            Save(preferencePath,new(desired.Width,desired.Height,maximize));
        };
    }
}

public partial class MainWindow
{
    internal Rect? PreviewWorkArea { get; private set; }

    private FrameworkElement? pageHeading;
    private bool shortShell;
    private Thickness HeadingMargin=>new(0,0,0,shortShell ? 10 : 22);

    private void InitializeWindowSize()
    {
        if (captureDirectory==null)
        {
            MinWidth=980;
            MinHeight=600;
            WindowSizing.Attach(this,readOnlyUseBuild?null:Path.Combine(store.DirectoryPath,"window-size.json"));
        }
        // Use the available height for scrolling content before scaling text. Keep at
        // least the old central column width even with the activity monitor open.
        ShellFrame.SizeChanged+=(_,e)=>
        {
            var size=e.NewSize;
            var ratio=Math.Min(1,Math.Min((size.Width-2)/1158,(size.Height-2)/598));
            if (ratio<=0) return;
            bool narrow=size.Width<1220;
            shortShell=size.Height<740;
            QuickJump.Width=narrow?92:140;
            UiProps.SetKeycapText(QuickJump,narrow?null:"Ctrl+K");
            ResourcePill.MaxWidth=narrow?350:382;
            NavigationWidth.Width=new GridLength(narrow?184:196);
            MonitorDrawer.Width=narrow?264:288;
            MonitorDrawer.Padding=narrow?new Thickness(10,10,10,10):new Thickness(16,12,14,12);
            foreach (var title in NavigationItems.Children.OfType<System.Windows.Controls.TextBlock>())
                title.Margin=shortShell?new Thickness(23,10,0,5):new Thickness(23,23,0,8);
            PageHost.Margin=new Thickness(narrow?12:24,shortShell?10:20,narrow?12:24,shortShell?8:16);
            if(pageHeading!=null)pageHeading.Margin=HeadingMargin;
            // Preserve active edits, popups and focus. Never scale the native resize border.
            ShellLayout.LayoutTransform=ratio>=1 ? Transform.Identity : new ScaleTransform(ratio,ratio);
        };
    }
}
