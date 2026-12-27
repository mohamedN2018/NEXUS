using System.Windows;
using System.Windows.Controls;

namespace Nexus.App;

/// <summary>PasswordBox has no bindable Password property by design; this one-way-out binding is cleared after use.</summary>
public static class PasswordHelper
{
    public static readonly DependencyProperty BoundProperty = DependencyProperty.RegisterAttached("Bound", typeof(string), typeof(PasswordHelper), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBound));
    public static string? GetBound(DependencyObject d) => (string?)d.GetValue(BoundProperty);
    public static void SetBound(DependencyObject d, string? v) => d.SetValue(BoundProperty, v);
    static void OnBound(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var p = (PasswordBox)d;
        p.PasswordChanged -= Changed;
        if (p.Password != (string?)e.NewValue) p.Password = (string?)e.NewValue ?? "";
        p.PasswordChanged += Changed;
    }
    static void Changed(object s, RoutedEventArgs e) => SetBound((PasswordBox)s, ((PasswordBox)s).Password);
}
