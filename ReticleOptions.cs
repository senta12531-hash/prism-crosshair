using System;
using System.Windows;
using System.Windows.Controls;

namespace Prism;

public partial class MainWindow
{
    private readonly StackPanel _ringOptions = new();
    private readonly StackPanel _dashOptions = new();
    private readonly StackPanel _dashSliders = new();
    private readonly StackPanel _hollowOptions = new();
    private readonly StackPanel _hollowSliders = new();
    private CheckBox _dashToggle = null!;
    private CheckBox _hollowToggle = null!;

    private void ConfigureReticleOptions()
    {
        GeometrySliders.Children.Add(_ringOptions);
        AddSlider(_ringOptions, "Высота эллипса", 40, 160, "%", r => r.RingHeight,
            (r, value) => r with { RingHeight = value }, r => r.Shape == ReticleShape.Ring);
        AddSlider(_ringOptions, "Длина дуги", 30, 360, "°", r => r.RingSweep,
            (r, value) => r with { RingSweep = value }, r => r.Shape == ReticleShape.Ring);

        GeometrySliders.Children.Add(_dashOptions);
        _dashToggle = AddReticleToggle(_dashOptions, "Пунктирные лучи", (r, enabled) => r with { DashedArms = enabled });
        _dashOptions.Children.Add(_dashSliders);
        AddSlider(_dashSliders, "Длина штриха", 1, 16, " px", r => r.DashLength,
            (r, value) => r with { DashLength = value }, r => SupportsArms(r) && r.DashedArms);
        AddSlider(_dashSliders, "Просвет пунктира", 1, 12, " px", r => r.DashSpace,
            (r, value) => r with { DashSpace = value }, r => SupportsArms(r) && r.DashedArms);

        AngleSliders.Children.Add(_hollowOptions);
        _hollowToggle = AddReticleToggle(_hollowOptions, "Полая центральная точка", (r, enabled) => r with { HollowDot = enabled });
        _hollowOptions.Children.Add(_hollowSliders);
        AddSlider(_hollowSliders, "Стенка точки", 1, 6, " px", r => r.DotStroke,
            (r, value) => r with { DotStroke = value }, r => HasReticleDot(r) && r.HollowDot);
    }

    private CheckBox AddReticleToggle(Panel parent, string title, Func<Reticle, bool, Reticle> edit)
    {
        var toggle = new CheckBox { Content = title, Margin = new Thickness(7, 0, 7, 0) };
        void Change(object sender, RoutedEventArgs e)
        {
            if (!_synchronizing)
                SetReticle(edit(_settings.Reticle, toggle.IsChecked == true));
        }
        toggle.Checked += Change;
        toggle.Unchecked += Change;
        parent.Children.Add(toggle);
        return toggle;
    }

    private static bool HasReticleDot(Reticle reticle) => reticle.CenterDot || reticle.Shape == ReticleShape.Dot;

    private void RefreshReticleOptions(Reticle reticle)
    {
        _ringOptions.Visibility = VisibleWhen(reticle.Shape == ReticleShape.Ring);
        _dashOptions.Visibility = VisibleWhen(SupportsArms(reticle));
        _dashToggle.IsChecked = reticle.DashedArms;
        _dashSliders.Visibility = VisibleWhen(reticle.DashedArms);
        _hollowOptions.Visibility = VisibleWhen(HasReticleDot(reticle));
        _hollowToggle.IsChecked = reticle.HollowDot;
        _hollowSliders.Visibility = VisibleWhen(reticle.HollowDot);
    }

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
