using System.ComponentModel;
using System.Windows;
using PlcMonitoringTutorial.ViewModels;

namespace PlcMonitoringTutorial.Views;

/// <summary>
/// MainWindow.xaml에 대한 상호작용 로직입니다.
/// MVVM 패턴을 준수하여 코드비하인드에는 창 종료 시 리소스 정리(Dispose)만 포함합니다.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.Dispose();
        }
        base.OnClosing(e);
    }
}
