using System.Windows;
using System.Windows.Controls;

namespace DreamAssistant.Desktop;

public static class UiProps
{
    public static readonly DependencyProperty IconDataProperty = DependencyProperty.RegisterAttached(
        "IconData", typeof(string), typeof(UiProps), new PropertyMetadata((string?)null));
    public static string? GetIconData(DependencyObject target) => (string?)target.GetValue(IconDataProperty);
    public static void SetIconData(DependencyObject target, string? value) => target.SetValue(IconDataProperty, value);

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.RegisterAttached(
        "BadgeText", typeof(string), typeof(UiProps), new PropertyMetadata((string?)null));
    public static string? GetBadgeText(DependencyObject target) => (string?)target.GetValue(BadgeTextProperty);
    public static void SetBadgeText(DependencyObject target, string? value) => target.SetValue(BadgeTextProperty, value);

    public static readonly DependencyProperty KeycapTextProperty = DependencyProperty.RegisterAttached(
        "KeycapText", typeof(string), typeof(UiProps), new PropertyMetadata((string?)null));
    public static string? GetKeycapText(DependencyObject target) => (string?)target.GetValue(KeycapTextProperty);
    public static void SetKeycapText(DependencyObject target, string? value) => target.SetValue(KeycapTextProperty, value);

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(UiProps), new PropertyMetadata(false));
    public static bool GetIsActive(DependencyObject target) => (bool)target.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject target, bool value) => target.SetValue(IsActiveProperty, value);

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius", typeof(CornerRadius), typeof(UiProps), new PropertyMetadata(new CornerRadius(7)));
    public static CornerRadius GetCornerRadius(DependencyObject target) => (CornerRadius)target.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject target, CornerRadius value) => target.SetValue(CornerRadiusProperty, value);

    public static readonly DependencyProperty ClearSearchProperty = DependencyProperty.RegisterAttached(
        "ClearSearch", typeof(bool), typeof(UiProps), new PropertyMetadata(false, (target, args) =>
        {
            if (target is not Button button) return;
            if ((bool)args.NewValue) button.Click += OnClearSearch;
            else button.Click -= OnClearSearch;
        }));
    public static bool GetClearSearch(DependencyObject target) => (bool)target.GetValue(ClearSearchProperty);
    public static void SetClearSearch(DependencyObject target, bool value) => target.SetValue(ClearSearchProperty, value);

    private static void OnClearSearch(object sender, RoutedEventArgs e)
    {
        if (sender is Button { TemplatedParent: TextBox { IsReadOnly: false } search })
        {
            search.Clear();
            search.Focus();
            e.Handled = true;
        }
    }

    public const string Search = "M11 6 A5 5 0 1 1 1 6 A5 5 0 1 1 11 6 M10 10 L15 15";
    public const string Close = "M2 2 L12 12 M12 2 L2 12";
}
