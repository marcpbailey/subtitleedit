using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nikse.SubtitleEdit.Logic;
using Nikse.SubtitleEdit.Logic.Config;
using Nikse.SubtitleEdit.Logic.ValueConverters;

namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

public class PickMatroskaTrackWindow : Window
{
    public PickMatroskaTrackWindow(PickMatroskaTrackViewModel vm)
    {
        vm.Window = this;
        UiUtil.InitializeWindow(this, GetType().Name);
        Title = vm.WindowTitle;
        Width = 1024;
        Height = 600;
        MinWidth = 800;
        MinHeight = 600;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DataContext = vm;

        var tracksView = MakeTracksView(vm);
        var subtitleView = MakeSubtitleView(vm);

        // FCCD track CRUD (visible only in container mode): New / Import add tracks and Delete
        // removes the selected track. Name and language metadata are edited in the table.
        var buttonNew = UiUtil.MakeButton(Se.Language.General.New + "…", vm.NewTrackCommand)
            .WithBindIsVisible(nameof(vm.IsContainerMode));
        var buttonImport = UiUtil.MakeButton(Se.Language.General.Import + "…", vm.ImportTrackCommand)
            .WithBindIsVisible(nameof(vm.IsContainerMode));
        var buttonDelete = UiUtil.MakeButton(Se.Language.General.Delete, vm.DeleteTrackCommand)
            .WithBindIsVisible(nameof(vm.IsContainerMode))
            .WithBindEnabled(nameof(vm.IsTrackSelected));
        var buttonExport = UiUtil.MakeButton(Se.Language.General.ExportDotDotDot, vm.ExportCommand);
        var buttonOk = UiUtil.MakeButtonOk(vm.OkCommand)
            .WithBindEnabled(nameof(vm.OkEnabled));
        var buttonCancel = UiUtil.MakeButtonCancel(vm.CancelCommand);
        var leftButtons = UiUtil.MakeControlBarLeft(buttonNew, buttonImport, buttonDelete, buttonExport);
        var rightButtons = UiUtil.MakeButtonBar(buttonOk, buttonCancel);
        var panelButtons = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) },
            },
        };
        panelButtons.Add(leftButtons, 0, 0);
        panelButtons.Add(rightButtons, 0, 2);

        var labelSubtitleCount = UiUtil.MakeLabel(new Binding(nameof(vm.SubtitleCountText)));

        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) },
            },
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Margin = UiUtil.MakeWindowMargin(),
            ColumnSpacing = 10,
            Width = double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        grid.Add(tracksView, 0);
        grid.Add(subtitleView, 0, 1);
        grid.Add(labelSubtitleCount, 1, 1);
        grid.Add(panelButtons, 2, 0, 1, 2);

        // Drag a subtitle file (or several) onto the picker to import it as a new track. A
        // transparent host wraps the content so drops register over the grid and the empty areas
        // alike (the same trick the main subtitle grid uses for drops over a DataGrid).
        var dropHost = new Border { Background = Brushes.Transparent, Child = grid };
        DragDrop.SetAllowDrop(dropHost, true);
        dropHost.AddHandler(DragDrop.DragOverEvent, vm.ImportFilesDragOver, RoutingStrategies.Bubble);
        dropHost.AddHandler(DragDrop.DropEvent, vm.ImportFilesDropped, RoutingStrategies.Bubble);

        Content = dropHost;

        //KeyDown += (_, e) => vm.OnKeyDown(e);
        AddHandler(KeyDownEvent, vm.OnKeyDownHandler, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: false);


        Loaded += (_, _) =>
        {
            Dispatcher.UIThread.InvokeAsync(() =>
            {
                vm.SelectAndScrollToRow(vm.InitialSelectionIndex());
                TableViewExtras.FocusRow(vm.TracksGrid);
                if (vm.ShouldOpenInNewAction)
                {
                    vm.NewTrackCommand.Execute(null);
                }
            }, DispatcherPriority.Input);
        };
    }

    private static Border MakeTracksView(PickMatroskaTrackViewModel vm)
    {
        var booleanToCheckMarkConverter = new BooleanToCheckMarkConverter();
        var isEditingCell = false;
        var dataGridTracks = TableViewExtras.MakeTableView(multiSelect: false);
        dataGridTracks.Width = double.NaN;
        dataGridTracks.Height = double.NaN;
        dataGridTracks.DataContext = vm;
        dataGridTracks.ItemsSource = vm.Tracks;

        // Content-sized (Auto) on the DataGrid; TableView treats Auto as star, so the
        // narrow columns get fixed widths and Name becomes the star column (the old
        // grid's star was on the trailing Forced column, which only fills space).
        var numberColumn = new SeTableViewColumn
        {
            Header = Se.Language.General.NumberSymbol,
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            CellTemplate = new FuncDataTemplate<MatroskaTrackInfoDisplay>((row, _) =>
            {
                if (row == null)
                {
                    return new TextBlock();
                }

                var text = new TextBlock
                {
                    Text = row.TrackNumber.ToString(),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    TextAlignment = TextAlignment.Right,
                    Margin = new Thickness(4, 0),
                };
                if (row.IsDirtyTrack)
                {
                    text.Foreground = Brushes.DodgerBlue;
                }

                return text;
            }),
            Width = new GridLength(60),
        };
        var nameColumn = new SeTableViewColumn
        {
            Header = Se.Language.General.Name,
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            CellTemplate = new FuncDataTemplate<MatroskaTrackInfoDisplay>((row, _) =>
            {
                if (row == null)
                {
                    return new TextBlock();
                }

                if (!vm.IsContainerMode)
                {
                    return new TextBlock { Text = row.Name };
                }

                var textBox = new TextBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(2, 1),
                    [!TextBox.TextProperty] = new Binding(nameof(MatroskaTrackInfoDisplay.Name)) { Mode = BindingMode.TwoWay },
                };
                textBox.GotFocus += (_, _) =>
                {
                    isEditingCell = true;
                    Dispatcher.UIThread.Post(textBox.SelectAll, DispatcherPriority.Background);
                };
                textBox.LostFocus += (_, _) => isEditingCell = false;
                textBox.AttachedToVisualTree += (_, _) =>
                {
                    if (row.FocusName)
                    {
                        row.FocusName = false;
                        textBox.Focus();
                        textBox.SelectAll();
                    }
                };
                return textBox;
            }),
            Width = new GridLength(170),
        };
        var languageColumn = new SeTableViewColumn
        {
            Header = "Lang",
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            CellTemplate = new FuncDataTemplate<MatroskaTrackInfoDisplay>((row, _) =>
            {
                if (row == null)
                {
                    return new TextBlock();
                }

                if (!vm.IsContainerMode)
                {
                    return new TextBlock { Text = row.Language };
                }

                var languageBox = new AutoCompleteBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Margin = new Thickness(0),
                    Padding = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    MinHeight = 0,
                    MinWidth = 0,
                    ItemsSource = vm.LanguageOptions,
                    ValueMemberBinding = new Binding(nameof(LanguageOption.Code)),
                    FilterMode = AutoCompleteFilterMode.StartsWith,
                    MinimumPrefixLength = 0,
                    ItemTemplate = new FuncDataTemplate<LanguageOption>((option, _) =>
                        new TextBlock
                        {
                            Text = option?.Display ?? string.Empty,
                            Margin = new Thickness(4, 2),
                            MinWidth = 130,
                        }),
                    [!InputElement.IsHitTestVisibleProperty] =
                        new Binding(nameof(MatroskaTrackInfoDisplay.IsSelectedRow)),
                    [!AutoCompleteBox.TextProperty] = new Binding(nameof(MatroskaTrackInfoDisplay.Language)) { Mode = BindingMode.TwoWay },
                };
                languageBox.Styles.Add(new Style(selector => selector.OfType<TextBox>())
                {
                    Setters =
                    {
                        new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                        new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                        new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                        new Setter(Layoutable.MinWidthProperty, 0d),
                        new Setter(Layoutable.MinHeightProperty, 0d),
                        new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Stretch),
                        new Setter(TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                        new Setter(TextBox.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                        new Setter(TextBox.TextAlignmentProperty, TextAlignment.Center),
                    },
                });
                languageBox.GotFocus += (_, _) =>
                {
                    isEditingCell = true;
                    languageBox.IsDropDownOpen = true;
                    Dispatcher.UIThread.Post(() =>
                        languageBox.FindDescendantOfType<TextBox>()?.SelectAll(), DispatcherPriority.Background);
                };
                languageBox.LostFocus += (_, _) =>
                {
                    languageBox.IsDropDownOpen = false;
                    isEditingCell = false;
                };
                return languageBox;
            }),
            Width = new GridLength(52),
        };
        var codecColumn = new SeTableViewColumn
        {
            Header = Se.Language.General.Codec,
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            Binding = new Binding(nameof(MatroskaTrackInfoDisplay.Codec)),
            Width = new GridLength(1, GridUnitType.Star),
            MinWidth = 80,
        };
        var defaultColumn = new SeTableViewColumn
        {
            Header = Se.Language.General.Default,
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            CellTemplate = new FuncDataTemplate<MatroskaTrackInfoDisplay>((row, _) =>
            {
                if (row == null)
                {
                    return new TextBlock();
                }

                var radio = new RadioButton
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    [!RadioButton.IsCheckedProperty] = new Binding(nameof(MatroskaTrackInfoDisplay.IsDefaultTrack)) { Mode = BindingMode.OneWay },
                };
                radio.Click += (_, _) => vm.ToggleDefaultTrack(row);
                return radio;
            }),
            Width = new GridLength(60),
        };
        var forcedColumn = new SeTableViewColumn
        {
            Header = Se.Language.General.Forced,
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            Binding = new Binding(nameof(MatroskaTrackInfoDisplay.IsForced)) { Mode = BindingMode.OneWay, Converter = booleanToCheckMarkConverter },
            Width = new GridLength(58),
        };
        var deleteColumn = new SeTableViewColumn
        {
            Header = string.Empty,
            CellTheme = UiUtil.TableViewCellTheme,
            HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
            CellTemplate = new FuncDataTemplate<MatroskaTrackInfoDisplay>((row, _) =>
            {
                if (row == null)
                {
                    return new TextBlock();
                }

                return new Button
                {
                    Content = "⛔️",
                    Background = Brushes.Transparent,
                    Padding = new Thickness(4, 0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Command = vm.DeleteRowCommand,
                    CommandParameter = row,
                    [!Visual.IsVisibleProperty] = new MultiBinding
                    {
                        Converter = new FuncMultiValueConverter<bool, bool>(values => values.All(value => value)),
                        Bindings =
                        {
                            new Binding(nameof(vm.IsContainerMode)) { Source = vm },
                            new Binding(nameof(MatroskaTrackInfoDisplay.IsSelectedRow)),
                        },
                    },
                };
            }),
            Width = new GridLength(32),
        };

        dataGridTracks.Columns.Add(numberColumn);
        dataGridTracks.Columns.Add(nameColumn);
        dataGridTracks.Columns.Add(languageColumn);
        dataGridTracks.Columns.Add(codecColumn);
        dataGridTracks.Columns.Add(defaultColumn);
        dataGridTracks.Columns.Add(forcedColumn);
        dataGridTracks.Columns.Add(deleteColumn);

        dataGridTracks.Bind(TableView.SelectedItemProperty, new Binding(nameof(vm.SelectedTrack)));
        dataGridTracks.SelectionChanged += vm.TracksGridSelectionChanged;
        dataGridTracks.DoubleTapped += (_, _) =>
        {
            if (!isEditingCell)
            {
                vm.OkCommand.Execute(null);
            }
        };
        vm.TracksGrid = dataGridTracks;

        // Add a track via the standard New button (below); per-row ✕ deletes. (No inline +.)
        return UiUtil.MakeBorderForControlNoPadding(dataGridTracks);
    }

    private static Border MakeSubtitleView(PickMatroskaTrackViewModel vm)
    {
        var fullTimeConverter = new TimeSpanToDisplayFullConverter();
        var shortTimeConverter = new TimeSpanToDisplayShortConverter();
        var dataGridSubtitle = TableViewExtras.MakeTableView(multiSelect: false);
        dataGridSubtitle.Width = double.NaN;
        dataGridSubtitle.Height = double.NaN;
        dataGridSubtitle.DataContext = vm;
        dataGridSubtitle.ItemsSource = vm.Rows;

        // No sorter here: the preview shows subtitle cues in subtitle order.
        dataGridSubtitle.Columns.AddRange(new TableViewColumn[]
        {
                new SeTableViewColumn
                {
                    Header = Se.Language.General.NumberSymbol,
                    CellTheme = UiUtil.TableViewCellTheme,
                    HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
                    Binding = new Binding(nameof(MatroskaSubtitleCueDisplay.Number)),
                    Width = new GridLength(60),
                },
                new SeTableViewColumn
                {
                    Header = Se.Language.General.Show,
                    CellTheme = UiUtil.TableViewCellTheme,
                    HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
                    Binding = new Binding(nameof(MatroskaSubtitleCueDisplay.Show)) { Converter = fullTimeConverter },
                    Width = new GridLength(120),
                },
                new SeTableViewColumn
                {
                    Header = Se.Language.General.Duration,
                    CellTheme = UiUtil.TableViewCellTheme,
                    HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
                    Binding = new Binding(nameof(MatroskaSubtitleCueDisplay.Duration)) { Converter = shortTimeConverter },
                    Width = new GridLength(90),
                },
                new SeTableViewColumn
                {
                    Header = Se.Language.General.TextOrImage,
                    CellTheme = UiUtil.TableViewCellTheme,
                    HeaderTheme = UiUtil.TableViewColumnHeaderTheme,
                    Width = new GridLength(1, GridUnitType.Star),
                    CellTemplate = new FuncDataTemplate<MatroskaSubtitleCueDisplay>((item, _) =>
                    {
                        var stackPanel = new StackPanel
                        {
                            Orientation = Orientation.Vertical,
                            Spacing = 5
                        };

                        // Add text if available
                        if (!string.IsNullOrEmpty(item.Text))
                        {
                            var textBlock = new TextBlock
                            {
                                Text = item.Text,
                                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                                MaxWidth = 300 // Adjust as needed
                            };
                            stackPanel.Children.Add(textBlock);
                        }

                        // Add image if available
                        if (item.Image != null)
                        {
                            var image = new Image
                            {
                                Source = item.Image.Source,
                                MaxHeight = 100, // Adjust as needed
                                MaxWidth = 200,  // Adjust as needed
                                Stretch = Avalonia.Media.Stretch.Uniform
                            };
                            stackPanel.Children.Add(image);
                        }

                        return stackPanel;
                    })
                },
        });

        return UiUtil.MakeBorderForControlNoPadding(dataGridSubtitle);
    }
}
