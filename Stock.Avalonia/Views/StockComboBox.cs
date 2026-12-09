using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Stock.Desktop;

/// <summary>Fills an invalid selection only after the item's bindings have settled.</summary>
public sealed class StockComboBox : ComboBox
{
    private bool fallbackQueued;
    protected override Type StyleKeyOverride=>typeof(ComboBox);

    public StockComboBox()
    {
        PlaceholderText="선택 항목 없음";
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        QueueFallback();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if(change.Property==SelectedIndexProperty||change.Property==ItemCountProperty||change.Property==ItemsSourceProperty)
            QueueFallback();
    }

    private void QueueFallback()
    {
        if(fallbackQueued||SelectedIndex>=0||ItemCount==0)return;
        fallbackQueued=true;
        Dispatcher.UIThread.Post(()=>
        {
            fallbackQueued=false;
            if(this.IsAttachedToVisualTree()&&SelectedIndex<0&&ItemCount>0)
                SetCurrentValue(SelectedIndexProperty,0);
        },DispatcherPriority.Background);
    }
}
