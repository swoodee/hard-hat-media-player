using System.Windows;
using System.Windows.Controls;
using HardHatMediaPlayer.ViewModels;

namespace HardHatMediaPlayer.Controls;

/// <summary>Cards for videos and folders; headings and actions keep their usual row.</summary>
public sealed class CardSelector : DataTemplateSelector
{
    public DataTemplate? Card { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is ItemRow { IsAction: false } ? Card : null;
}
