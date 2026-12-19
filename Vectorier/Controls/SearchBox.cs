using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Vectorier.Services.Localization;

namespace Vectorier.Controls;

public sealed class SearchBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    private readonly Button _clear;

    public SearchBox()
    {
        _clear = new Button { IsVisible = false };
        _clear.Classes.Add("search-clear");
        var icon = new PathIcon { Width = 12, Height = 12 };
        icon.Bind(PathIcon.DataProperty, this.GetResourceObservable("Icon.Close"));
        _clear.Content = icon;
        AutomationProperties.SetName(_clear, Loc.T("Clear search"));
        ToolTip.SetTip(_clear, Loc.T("Clear search"));
        _clear.Click += (_, _) =>
        {
            SetCurrentValue(TextProperty, string.Empty);
            Focus();
        };
        InnerRightContent = _clear;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_clear != null && (change.Property == TextProperty || change.Property == IsReadOnlyProperty))
            _clear.IsVisible = !IsReadOnly && !string.IsNullOrEmpty(Text);
    }
}
