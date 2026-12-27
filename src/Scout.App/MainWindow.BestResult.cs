using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace Scout;

public partial class MainWindow
{
    async void BestResult_Open(object sender,RoutedEventArgs e)
    {
        if((sender as FrameworkElement)?.TemplatedParent is ContentPresenter{Content:ResultItem item})await ExecuteItem(item);
    }
    // The button of the best match already ran on the first click; the second one must not run it again.
    void Results_DoubleClick(object sender,MouseButtonEventArgs e)
    {
        for(var node=e.OriginalSource as DependencyObject;node is Visual&&!ReferenceEquals(node,Results);node=VisualTreeHelper.GetParent(node))
            if(node is Button)return;
        Results_Open(sender,e);
    }
    /// <summary>The footer keeps the accent unless the tall row, already selected, is showing its own button.</summary>
    void ShowFooterEmphasis(ResultItem? item)
        =>OpenButton.SetResourceReference(StyleProperty,item is {IsBest:true,BestActionVisibility:Visibility.Visible}?"SecondaryButton":"PrimaryButton");
}
