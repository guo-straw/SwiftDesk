using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
class Fixture : Window {
    int counter;
    TextBox entry;
    TextBlock status;
    [STAThread] static void Main() { new Application().Run(new Fixture()); }
    Fixture() {
        Title="SwiftDesk Bench 7149 "+Environment.GetCommandLineArgs()[1]; Width=500; Height=275; ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        ContentRendered+=delegate { Topmost=true; Activate(); Topmost=false; };
        StackPanel panel=new StackPanel {Margin=new Thickness(20,12,20,10)};
        Content=panel;
        panel.Children.Add(new TextBlock {Text="SwiftDesk  /  本地性能测试",FontSize=17,FontWeight=FontWeights.Bold});
        panel.Children.Add(new TextBlock {Text="只使用临时数据，测试后窗口自动关闭。",Margin=new Thickness(0,4,0,12)});
        entry=new TextBox {FontSize=16,Height=30,Text="sample"};
        AutomationProperties.SetAutomationId(entry,"sampleBox");
        AutomationProperties.SetName(entry,"Sample");
        panel.Children.Add(entry);
        UniformGridRow(panel);
        status=new TextBlock {FontSize=17,Text="Count 0",Margin=new Thickness(0,10,0,0)};
        AutomationProperties.SetAutomationId(status,"result");
        panel.Children.Add(status);
        DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromMinutes(2)};
        timer.Tick+=delegate {Close();};timer.Start();
    }
    void UniformGridRow(StackPanel panel){
        StackPanel row=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,12,0,0)};
        panel.Children.Add(row);
        foreach(string label in new[]{"Add","Check","Reset"}) {
            Button button=new Button {Content=label,Width=130,Height=34,Margin=new Thickness(0,0,10,0)};
            AutomationProperties.SetAutomationId(button,label);
            button.Click+=delegate {
                if(label=="Add") status.Text="Count "+(++counter);
                if(label=="Reset"){counter=0; status.Text="Count 0";entry.Text="sample";}
                if(label=="Check") status.Text=entry.Text=="测试7149"?"Matched":"Mismatch";
            };
            row.Children.Add(button);
        }
    }
}
