using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;

namespace Stock.Desktop;

/// <summary>Creates only the active editor and places a fixed unit or unit selector beside it.</summary>
public sealed class SettingInput : ContentControl
{
    public SettingInput(){DataContextChanged+=(_,_)=>BuildEditor();}

    private void BuildEditor()
    {
        if(DataContext is not LegacyParameter parameter){Content=null;return;}
        Control editor;
        Control? suffix=null;
        if(parameter.IsBool)
        {
            var check=new CheckBox{Content="사용"};
            check.Bind(CheckBox.IsCheckedProperty,new Binding(nameof(LegacyParameter.BoolValue)){Mode=BindingMode.TwoWay});
            editor=check;
        }
        else if(parameter.IsChoice)
        {
            var combo=new StockComboBox{HorizontalAlignment=HorizontalAlignment.Stretch,
                DisplayMemberBinding=new Binding("Label"),SelectedValueBinding=new Binding("Value")};
            combo.Bind(ItemsControl.ItemsSourceProperty,new Binding(nameof(LegacyParameter.Choices)));
            combo.Bind(SelectingItemsControl.SelectedValueProperty,new Binding(nameof(LegacyParameter.Text)){Mode=BindingMode.TwoWay});
            editor=combo;
        }
        else
        {
            var box=new TextBox();
            box.Bind(TextBox.TextProperty,new Binding(nameof(LegacyParameter.InputText)){Mode=BindingMode.TwoWay});
            box.LostFocus+=(_,_)=>parameter.NormalizeNumber();
            var displayUnit=parameter.DisplayUnit;
            if(displayUnit.Length>0)
                suffix=new TextBlock{Text=displayUnit,FontSize=12,Opacity=.85,IsHitTestVisible=false,
                    VerticalAlignment=VerticalAlignment.Center,Margin=new(6,0,0,0)};
            AutomationProperties.SetName(box,displayUnit.Length>0?$"{parameter.Label} ({displayUnit})":parameter.Label);
            editor=box;
        }

        editor.IsEnabled=!parameter.ReadOnly;editor.Height=32;editor.Margin=new(0);
        if(editor is TemplatedControl input)input.Padding=new(8,4);
        editor.DataContext=DataContext;

        if(parameter.HasTimeUnit)
        {
            var unit=new StockComboBox{Width=116,Height=32,Margin=new(4,0,0,0),
                DisplayMemberBinding=new Binding("Label"),SelectedValueBinding=new Binding("Value"),DataContext=DataContext};
            AutomationProperties.SetName(unit,parameter.Label+" 단위");
            unit.Bind(ItemsControl.ItemsSourceProperty,new Binding(nameof(LegacyParameter.UnitChoices)));
            unit.Bind(SelectingItemsControl.SelectedValueProperty,new Binding(nameof(LegacyParameter.Unit)){Mode=BindingMode.TwoWay});
            if(suffix is {} scale)
            {
                var pair=new StackPanel{Orientation=Orientation.Horizontal};
                pair.Children.Add(scale);pair.Children.Add(unit);
                suffix=pair;
            }
            else suffix=unit;
        }

        if(suffix==null){Content=editor;return;}
        var grid=new Grid{ColumnDefinitions=new("*,Auto"),IsEnabled=!parameter.ReadOnly};
        Grid.SetColumn(suffix,1);grid.Children.Add(editor);grid.Children.Add(suffix);Content=grid;
    }
}
