using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Nikse.SubtitleEdit.Logic;
using Nikse.SubtitleEdit.Logic.Config;

namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

public class TrackMetadataWindow : Window
{
    public TrackMetadataWindow(TrackMetadataViewModel vm)
    {
        UiUtil.InitializeWindow(this, GetType().Name);
        Bind(TitleProperty, new Binding(nameof(vm.Title)));
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        vm.Window = this;
        DataContext = vm;

        var labelLanguage = new TextBlock
        {
            Text = Se.Language.General.Language,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        var textLanguage = new TextBox
        {
            Width = 320,
            [!TextBox.TextProperty] = new Binding(nameof(vm.Language)) { Mode = BindingMode.TwoWay },
        };

        var labelName = new TextBlock
        {
            Text = Se.Language.General.Name,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        var textName = new TextBox
        {
            Width = 320,
            [!TextBox.TextProperty] = new Binding(nameof(vm.TrackName)) { Mode = BindingMode.TwoWay },
        };

        var buttonOk = UiUtil.MakeButtonOk(vm.OkCommand);
        var buttonCancel = UiUtil.MakeButtonCancel(vm.CancelCommand);
        var buttonPanel = UiUtil.MakeButtonBar(buttonOk, buttonCancel);

        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) },
            },
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) },
            },
            Margin = UiUtil.MakeWindowMargin(),
            RowSpacing = 8,
            ColumnSpacing = 6,
        };

        // GridExtensions.Add(control, row, column, rowSpan, columnSpan)
        grid.Add(labelLanguage, 0, 0);
        grid.Add(textLanguage, 0, 1);
        grid.Add(labelName, 1, 0);
        grid.Add(textName, 1, 1);
        grid.Add(buttonPanel, 2, 0, 1, 2);

        Content = grid;
    }
}
