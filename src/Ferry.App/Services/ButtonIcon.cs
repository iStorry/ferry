using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Ferry.App.Services;

/// <summary>An icon before the words of a button, which stay its content: a screen reader says them, and code can change them.</summary>
public static class ButtonIcon
{
    private static readonly Dictionary<string, DataTemplate> Templates = [];

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(ButtonIcon), new PropertyMetadata("", OnGlyphChanged));

    public static string GetGlyph(DependencyObject element) => (string)element.GetValue(GlyphProperty);

    public static void SetGlyph(DependencyObject element, string value) => element.SetValue(GlyphProperty, value);

    private static void OnGlyphChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ContentControl button)
            button.ContentTemplate = e.NewValue is string { Length: > 0 } glyph ? For(glyph) : null;
    }

    private static DataTemplate For(string glyph)
    {
        if (!Templates.TryGetValue(glyph, out var template))
        {
            Templates[glyph] = template = (DataTemplate)XamlReader.Load($$"""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <StackPanel Orientation="Horizontal" Spacing="8">
                        <FontIcon Glyph="&#x{{(int)glyph[0]:X4}};" FontSize="16" VerticalAlignment="Center" />
                        <TextBlock Text="{Binding}" VerticalAlignment="Center" />
                    </StackPanel>
                </DataTemplate>
                """);
        }
        return template;
    }
}
