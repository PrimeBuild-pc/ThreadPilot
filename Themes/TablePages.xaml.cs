namespace ThreadPilot.Themes
{
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;

    public partial class TablePages : ResourceDictionary
    {
        public TablePages()
        {
            this.InitializeComponent();
        }

        // The wheel over a closed value would change it while the user is only scrolling the page.
        private void ValueComboBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is ComboBox { IsDropDownOpen: false } box)
            {
                e.Handled = true;
                (VisualTreeHelper.GetParent(box) as UIElement)?.RaiseEvent(
                    new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
            }
        }
    }
}
