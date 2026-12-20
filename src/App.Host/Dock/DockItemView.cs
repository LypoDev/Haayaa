using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Haayaa.Core.Settings;

namespace Haayaa.Host.Dock;

/// <summary>
/// Visuel d'un élément du dock : icône (avec agrandissement au survol et rebond au lancement),
/// indicateur d'application ouverte / active / demandant l'attention, surbrillance au survol.
/// </summary>
internal sealed class DockItemView : Grid
{
    private readonly Border _hover = new() { CornerRadius = new CornerRadius(10), Opacity = 0, IsHitTestVisible = false };
    private readonly Grid _iconHost = new() { IsHitTestVisible = false };
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _placeholder = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
    private readonly Border _indicator = new() { IsHitTestVisible = false, Opacity = 0 };
    private readonly Border _line = new() { IsHitTestVisible = false };
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _lift = new();
    private readonly TranslateTransform _drag = new();
    private DockPosition _edge = DockPosition.Bottom;
    private double _iconSize = 44;
    private bool _hoverHighlight;
    private (DockPosition, bool, bool, bool, bool)? _indicatorState;

    public DockItemView(DockItem item)
    {
        Item = item;
        Background = Brushes.Transparent; // zone cliquable pleine
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        RenderTransform = _drag;

        if (item.Kind == DockItemKind.Separator)
        {
            _line.SetResourceReference(Border.BackgroundProperty, "TextMutedBrush");
            _line.Opacity = 0.35;
            Children.Add(_line);
            IsHitTestVisible = false;
            return;
        }

        _hover.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _iconHost.RenderTransform = new TransformGroup { Children = { _scale, _lift } };
        _iconHost.Children.Add(_placeholder);
        _iconHost.Children.Add(_image);
        Children.Add(_hover);
        Children.Add(_iconHost);
        Children.Add(_indicator);

        ToolTipService.SetInitialShowDelay(this, 250);
        ToolTipService.SetBetweenShowDelay(this, 0);
        ToolTipService.SetShowsToolTipOnKeyboardFocus(this, false);
        item.PropertyChanged += OnItemChanged;
        Update();
    }

    public DockItem Item { get; }

    public bool IsSeparator => Item.Kind == DockItemKind.Separator;

    /// <summary>Déplacement visuel pendant un glisser (réordonnancement).</summary>
    public TranslateTransform DragOffset => _drag;

    /// <summary>Taille et orientation selon le bord du dock.</summary>
    public void ApplyLayout(DockPosition edge, double iconSize, bool hoverHighlight)
    {
        _edge = edge;
        _iconSize = iconSize;
        _hoverHighlight = hoverHighlight;
        var horizontal = edge == DockPosition.Bottom;

        if (IsSeparator)
        {
            if (horizontal)
            {
                Width = 13;
                Height = iconSize + 14;
                _line.Width = 1;
                _line.Height = iconSize * 0.62;
                _line.Margin = new Thickness(0, 0, 0, 4);
            }
            else
            {
                Width = iconSize + 20;
                Height = 13;
                _line.Width = iconSize * 0.62;
                _line.Height = 1;
                _line.Margin = new Thickness(0);
            }

            _line.HorizontalAlignment = HorizontalAlignment.Center;
            _line.VerticalAlignment = VerticalAlignment.Center;
            return;
        }

        _iconHost.Width = iconSize;
        _iconHost.Height = iconSize;
        _placeholder.FontSize = Math.Round(iconSize * 0.42);
        if (horizontal)
        {
            Width = iconSize + 12;
            Height = iconSize + 14;
            _iconHost.HorizontalAlignment = HorizontalAlignment.Center;
            _iconHost.VerticalAlignment = VerticalAlignment.Top;
            _iconHost.Margin = new Thickness(0, 3, 0, 0);
            _iconHost.RenderTransformOrigin = new Point(0.5, 1.0);
            _hover.Margin = new Thickness(1, 0, 1, 2);
            _indicator.HorizontalAlignment = HorizontalAlignment.Center;
            _indicator.VerticalAlignment = VerticalAlignment.Bottom;
            _indicator.Margin = new Thickness(0, 0, 0, 2);
            ToolTipService.SetPlacement(this, PlacementMode.Top);
        }
        else
        {
            Width = iconSize + 20;
            Height = iconSize + 12;
            _iconHost.HorizontalAlignment = HorizontalAlignment.Center;
            _iconHost.VerticalAlignment = VerticalAlignment.Center;
            _iconHost.Margin = new Thickness(0);
            _iconHost.RenderTransformOrigin = new Point(0.5, 0.5);
            _hover.Margin = new Thickness(3, 1, 3, 1);
            _indicator.HorizontalAlignment = edge == DockPosition.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _indicator.VerticalAlignment = VerticalAlignment.Center;
            _indicator.Margin = new Thickness(1, 0, 1, 0);
            ToolTipService.SetPlacement(this, edge == DockPosition.Left ? PlacementMode.Right : PlacementMode.Left);
        }

        UpdateIndicator();
    }

    /// <summary>Agrandissement (effet de loupe du dock flottant).</summary>
    public void SetZoom(double scale, bool animate)
    {
        if (IsSeparator)
        {
            return;
        }

        if (animate)
        {
            var anim = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
        else
        {
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _scale.ScaleX = scale;
            _scale.ScaleY = scale;
        }
    }

    /// <summary>Surbrillance au survol (barres latérales, ou dock sans effet de loupe).</summary>
    public void SetHover(bool hover)
    {
        if (IsSeparator)
        {
            return;
        }

        var target = hover && _hoverHighlight ? 1.0 : 0.0;
        _hover.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(120)));
    }

    /// <summary>Effet d'appui.</summary>
    public void Press(bool pressed)
    {
        if (IsSeparator)
        {
            return;
        }

        _iconHost.BeginAnimation(OpacityProperty, new DoubleAnimation(pressed ? 0.7 : 1.0, TimeSpan.FromMilliseconds(80)));
    }

    /// <summary>Rebond indiquant qu'une application démarre.</summary>
    public void Bounce()
    {
        var horizontal = _edge == DockPosition.Bottom;
        var distance = _iconSize * 0.32 * (horizontal ? -1 : _edge == DockPosition.Left ? 1 : -1);
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(900) };
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(distance, KeyTime.FromPercent(0.22), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.45), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(distance * 0.45, KeyTime.FromPercent(0.66), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.88), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        _lift.BeginAnimation(horizontal ? TranslateTransform.YProperty : TranslateTransform.XProperty, anim);
    }

    public void Detach() => Item.PropertyChanged -= OnItemChanged;

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            Update();
        }
        else
        {
            Dispatcher.BeginInvoke(Update);
        }
    }

    private void Update()
    {
        if (IsSeparator)
        {
            return;
        }

        _image.Source = Item.Icon;
        _placeholder.Text = Item.Icon is null && Item.Name.Length > 0 ? Item.Name[..1].ToUpperInvariant() : string.Empty;
        ToolTip = Item.ToolTipText;
        Opacity = Item.Pin is { Exists: false } ? 0.5 : 1;
        UpdateIndicator();
    }

    private void UpdateIndicator()
    {
        if (IsSeparator)
        {
            return;
        }

        // Les animations ne sont relancées que si l'état affiché change (sinon le clignotement saccaderait à chaque actualisation).
        var state = (_edge, Item.IsRunning, Item.IsActive, Item.WindowCount > 1, Item.NeedsAttention);
        if (state == _indicatorState)
        {
            return;
        }

        _indicatorState = state;
        var horizontal = _edge == DockPosition.Bottom;
        var length = Item.IsActive ? 16.0 : Item.WindowCount > 1 ? 10.0 : 5.0;
        if (horizontal)
        {
            _indicator.Width = length;
            _indicator.Height = 4;
        }
        else
        {
            _indicator.Width = 4;
            _indicator.Height = length;
        }

        _indicator.CornerRadius = new CornerRadius(2);
        _indicator.SetResourceReference(Border.BackgroundProperty,
            Item.NeedsAttention ? "WarningBrush" : Item.IsActive ? "AccentBrush" : "TextMutedBrush");

        var target = Item.IsRunning ? 1.0 : 0.0;
        if (Item.NeedsAttention)
        {
            var pulse = new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            _indicator.BeginAnimation(OpacityProperty, pulse);
        }
        else
        {
            _indicator.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(200)));
        }
    }
}
