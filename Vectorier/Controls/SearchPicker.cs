using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Vectorier.Services.Localization;

namespace Vectorier.Controls;

public sealed class SearchPicker : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public static readonly StyledProperty<IEnumerable<string>?> ItemsSourceProperty =
        AvaloniaProperty.Register<SearchPicker, IEnumerable<string>?>(nameof(ItemsSource));
    public static readonly StyledProperty<string?> SelectedItemProperty =
        AvaloniaProperty.Register<SearchPicker, string?>(nameof(SelectedItem), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<SearchPicker, string?>(nameof(PlaceholderText));

    public IEnumerable<string>? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public string? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public string? PlaceholderText { get => GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }
    public event EventHandler? Picked;

    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis };

    public SearchPicker()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Padding = new Thickness(8, 4);
        var arrow = new PathIcon { Width = 11, Height = 11, Margin = new Thickness(6, 0, 0, 0) };
        arrow.Bind(PathIcon.DataProperty, this.GetResourceObservable("Icon.ChevronDown"));
        DockPanel.SetDock(arrow, Dock.Right);
        Content = new DockPanel { Children = { arrow, _label } };
        Click += (_, _) => ShowChoices(this, ItemsSource ?? [], value =>
        {
            if (SelectedItem == value) return;
            SetCurrentValue(SelectedItemProperty, value);
            Picked?.Invoke(this, EventArgs.Empty);
        }, PlaceholderText);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedItemProperty || change.Property == PlaceholderTextProperty)
        {
            _label.Text = SelectedItem ?? PlaceholderText;
            AutomationProperties.SetName(this, _label.Text ?? "");
        }
    }

    internal static void ShowChoices(Button anchor, IEnumerable<string> choices, Action<string> pick,
        string? emptyText = null, Func<string, Button>? preview = null, Action? closed = null)
    {
        var options = choices.ToArray();
        var search = new SearchBox { PlaceholderText = Loc.T("Search…") };
        var list = new ListBox { MaxHeight = 260, Classes = { "compact" } };
        var empty = new TextBlock { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        var panel = new StackPanel { Width = Math.Clamp(anchor.Bounds.Width, 240, 380), Spacing = 4,
            Children = { search, list, empty } };
        var flyout = new Flyout { Content = panel };
        list.ItemTemplate = new FuncDataTemplate<string>((name, _) =>
        {
            var row = new DockPanel();
            if (preview != null) row.Children.Add(preview(name));
            row.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            ToolTip.SetTip(row, name);
            return row;
        });

        void Filter()
        {
            var query = search.Text?.Trim() ?? "";
            var matches = options.Where(s => s.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            list.IsVisible = matches.Length > 0;
            empty.IsVisible = !list.IsVisible;
            empty.Text = options.Length == 0 ? emptyText ?? Loc.T("Nothing to pick") : Loc.T("No matches");
            if (list.IsVisible)
            {
                list.SelectedIndex = 0;
                list.ScrollIntoView(0);
            }
        }

        void Choose(string name)
        {
            flyout.Hide();
            pick(name);
        }

        list.Tapped += (_, e) =>
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<Button>(true) != null) return;
            if (source.FindAncestorOfType<ListBoxItem>(true)?.Content is string name) Choose(name);
        };
        search.TextChanged += (_, _) => Filter();
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) flyout.Hide();
            else if (e.Key == Key.Enter && list.SelectedItem is string name) Choose(name);
            else if (search.IsFocused && e.Key is Key.Up or Key.Down && list.ItemCount > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.ItemCount - 1);
                list.ScrollIntoView(list.SelectedIndex);
            }
            else return;
            e.Handled = true;
        };
        Filter();
        flyout.Opened += (_, _) => search.Focus();
        flyout.Closed += (_, _) => closed?.Invoke();
        flyout.ShowAt(anchor);
    }
}
