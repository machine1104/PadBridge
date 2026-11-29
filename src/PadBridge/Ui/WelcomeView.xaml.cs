using System.Windows;
using System.Windows.Controls;

namespace PadBridge.Ui;

public partial class WelcomeView : UserControl
{
    public event Action<AppMode>? ModeChosen;

    public WelcomeView() => InitializeComponent();

    private void Sender_Click(object sender, RoutedEventArgs e) => ModeChosen?.Invoke(AppMode.Sender);

    private void Receiver_Click(object sender, RoutedEventArgs e) => ModeChosen?.Invoke(AppMode.Receiver);
}
