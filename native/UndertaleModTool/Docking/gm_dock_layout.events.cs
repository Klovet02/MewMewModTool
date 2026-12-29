using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    private sealed class EventCategoryChoice
    {
        public string Name { get; set; }
        public EventType Type;
        public string Mode;
        public ImageBrush IconMask { get; set; }
        public override string ToString() => Name ?? "";
    }
    private static readonly Dictionary<string, string> EventIconImageData = new(StringComparer.Ordinal)
    {
        ["Create"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABWUlEQVR42q2VvUpDQRSEJ5oiVlYipBMJBMFKFKxSGI0gPkHewU4IKXwGwYB2WihIbEQFKwsbCzFqLxaChaXxJzbCZ+EELuFubhKycDi7Z2cGdnfuuSlAwxwjCfsTkmqSWpJw3EkqBRlAKBaAH/7HNVAF9oEv13bieCGxrIkfwHTM/q5FK70ILgIHJrTFrrwuR3CnrhWSBA8N3PP6xusjIB/Bzbp+nCT4YuASkPN8IwaXBlrAc7Qe98op5zFJb5IuJF0G3jQVwQdtc+u8JulT0rqkpxhcTlJGUiPJNkXgxEfNd7FV3ZhiL7aZAn59P6Mx+5sW2+rVhwJWTdruqM+4ft6PsdtxZvJ4pFbr8GhfgmWTq8A8sAy8Aw8hTpJgifhRD3GSuk3GuSJpTlJBUlNSNkRIJwg2nV8l3Ue8+z1I+2pHw8esAY+erwx6hwIm3Q/xt1vuhk8N+xfwB34vXZUYERnhAAAAAElFTkSuQmCC",
        ["Destroy"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABMklEQVR42uXUvUpcYRAG4Gddo2KsFAURQQwES6/Aq0gRsNNiL8BrECwERSxsbISARS4igkQbL8DKImSDFiIiokGZNLPh4+iuP6yVA8M7zJx3PubMTy0idFN6OsTq2ENU9AD97Ui9HRKuYw5ruEzfEJawgcZjpFpRcg2DiVc4xjBGK5xf+ItP+UDgOpGIaOlyvF5WWnnKkvfxHSe4wXm+Oob74r+eZRXDGMB0ch+U/GZd/vFIZ9vpz05NackdmviWOIrJjDXxB+P4muV+SI5qU1oaEbGV9kJEzBaxmYhopL2a39ZLfrvBvk3cxmLh/4KttK9fuildX713lrD031dGqtz9Z1+bvsQpXBT+Teym/fGpa/N/NHOfd3CKEUxk7BS/c7Dn8fk5g334gitzVOV3/Tj8A/hIHnZfmP/RAAAAAElFTkSuQmCC",
        ["Alarm"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABgklEQVR42q2VMUsDQRCFv2ipIAiCptHSSlJqY2VjkUZIIYH8BLHTyk5EkCBY2AjaKlgoKioiWqlIGi1ERQSLiEXSiWCCz2YOJscmlyILy928efPYuZnZS0mik6srZhcBAXVgE+huErcO1Iy70eCRFO0lNa66pFHnj/awpJ8Ydznye2LZERYMm5B0Kqli+1zSpPnmHf8rJPhkzpzZJy7gTtKtsy+NkzX7LSQ4J2nN3j+NmA+knDNf1ewVlxEEAqKTpB12JOnG2QPGeYjHx8WmjViI4Y/2jT02a9yZVoJ7Rkq1IYhxDz0W78Nx4MX6y693YAgoAR/AleHXQKZVYwP8BbBdoAyMAINAv+F1INWssZG0b2nQ5pak41Ypb9sz38bY5uy50+qEWCvIWqPZyfqM85rUNkjqdWOYDfij1qqYcKIgkg7cmNUklSTdS/p1+EUoNiS2aAFbkjKSzuw0VZvhMUlF46wmCU6526MnocLPscskWOW0q/J3QpULsRgAUp3+BfwDeaZ5NanfuwUAAAAASUVORK5CYII=",
        ["Step"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABQElEQVR42q2VvytGURzGP68fxWBQZEB+ZGCTwV9gYTBYlT/C5E+QzaAoZVGkDGzKYLKIerFIGQzyI5tSlo/l3LpO59z3Jd96uqfvc+5z73nuc86tqfxntSR6k8AN8AWcA1O/UlRj1P1Zt4k5WcSNGdM116xgvOS+zEImEr1aMx62ZwR7SuNp4Ax4AHaA7ioPFzJLXgx8l/oQcdtVHk4lxOolfinBv6mDOQ+vgOtEr6jRjB0jVTm8DNdHYB9YL3FjGY87i0FbglwB1oBXYCB66FNG8KMq2B3qhnofPHpXewM3rn5GHr6o/bmPUuAiumm+xJ1E3HFVsIs6qMjnHvAc9jpAvdFeLrCq3qlbwQbUVnUo5HFYnVUHqnLYCNPqV/DtqBT4PwsuR/6dNjocflu7zZyHVehQD8Pbbabm1P77F/ANYYasNHrwpcQAAAAASUVORK5CYII=",
        ["Collision"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAAA5ElEQVR42u3TLU6DQRAG4KdASAokdZwAQRrq8ByCO2CRFWhELbKqmiNgCQ6FogEugCAYfkICL2YITflaVQxhks1m9/3ZmdndVhKLjCULjn/D3zFs4wyDObpBcdo/kCTTo5Pv6DXgvQm8M403GUrSL8Fjku7EfjfJQ2H9Jm2rHvYxtvGONwT7VdI9dqugS2ziFadYxmrN1zj6MnzC2pye7eED53M4z1hfqUUXWyV6wQ5OKsMhLoo3xEFxDnFViSzhdtalSHJTfRo1YKPC7pq0TWYbScZJTmccprBxcRsv5f8v/2XDTyzfJPkY/q0UAAAAAElFTkSuQmCC",
        ["Keyboard"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABd0lEQVR42s3UPWuVQRAF4OeaG+IniiEIghgQ8YP4UURBBNOkC8E/YCFYpfE/iASxERsrbUQLW9MpwU4LSRFFBFOl1yIRDEmhx8K54U3SvTeFAwNnd2fOzp6d3U4Su2l77LL1CE9iHmstfb44dOrIi7iEzy0Lu4hPuNwjDF7jVkvCl7iJTo9wBYf7lG8VR7o1GMSP0qKNTWI/SCL/bK5wG58rji1ts1o39QzHa9enOIQ7eIgDuI+7Nf8EE5Vre4WPk0wXnkjyoPBokneFh5NsJPmW5HzN3avcJNlC+CLJQJKrSTpJRpJcqfXRJBcKjyU5VXg8yVDlJolu48hd/MbHGn8vh+VG3JcGXmjk7nh6y7iGJYyVbks4ikf4ULq9xfPS+StuNzdsVvirEk5jH0YKD+IEzlT8WQxhAOdwrHJ3XMpsH20zu13DYApv8BMHS8/1qnodf6p510qqvY3YqeLYrHAm/dtMs8JXuIHrLZ/e++LY/L7+3x/7L3wBn2UF3t1dAAAAAElFTkSuQmCC",
        ["Mouse"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABFklEQVR42q2UPS9EQRSGn7u2UYiaBJ3EUohCofLVUohOovJDlH6AXiVKrURlKzpkO5VdH62Ekn0URnJzc+/s3cm+yUnOzNz3yTkzcydTGaUakbVjYB0YBwwxCawBJ5UutRhN9c4/HYa5f6HuhbyjThT9ZRVeAKsh70c6WAQuB7XcAvaH2LKtsAWVwM2Ec9iOAZcTgEv5QbOw2AXugRdgFngN821gLOTvwAPQA6aApzwgG/U9LFZ4CuyGygxVNYDv3Pd94AfIgGngGjiqAi4AMyHqqhU7lI+ELj9jwF4C8C0GfEwAdmLAdgLwZtDjcGV93Rb9ZcCVIYAbdYCoOzVgB2XeKiDqnHqmPqtfIbrquTpf5Rv5r/cLsPh8grg8QOUAAAAASUVORK5CYII=",
        ["Other"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABAUlEQVR42q2VPUpDQRRGT+SJpZ0Gq4C9BBsLwSqdO7BwDYKF4BokK7ATAlqLvXY2Ihqyh1gZDYI/eGxeESQ3My95FwaGmflOcb+POw2VOmspcd8BroEhMAIGQBdohgo1WmfGNVJ3puki2InpGqqtHOCu+mpenat7k/piShcOgNVMD/aBb+BulinbFUxtAu0qLtcSm4cK+hegnwJeAu+ZwBugl5PD08zYbObmEPUqAexUCTbqlvoTwC4i3SyXn4Dn4O42EhWZzf+aMLEAnHfarAMfwBqwAhwuOr4EloHxv/PfecYX6lFpwr3aLfdv6kakSQFRj9XPEvZYuh++b9T9BfwB6tM2fC+KVTIAAAAASUVORK5CYII=",
        ["Draw"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABlElEQVR42q2VsS9DURTGf6WoFN1N/QckNBLU0HSREJMEAwmD/0BMuhtsIvwFzBImAwbSGhoSMTCJvUkVHZonn8F5dfvSUtWT3Nxz7n3n3O+797v3hSTRTuuwPgt4gKwVHb+Z5lkNQoZQwBNwCIwCU8Ax8AB0/QKqAswDcSCEJPRlm+ZPWDxicTNty3II2yofQAp4BHaAsiFu1vqrnq3wom8rSkrVQRGTtG59cG7XR+gPeJJOJI1J6q+TEJWUt6S8pL5GBf1T7gTugWvgFegFhh1KZ0AC2LP+AqrbVWvOoew7K97Y2KqkI/MXbG7R4pzz/X6QsiRlzL+0+M7Z15kAxSUbz1qcCVKumI6OgElgDhgCcjYfCRA7AFaAccuJW40qwoKDZimAxqffU+ewlp28gku5LOlNUrqBcAd/EHXacsuusCNGrwDMBuiVTOiJBqJ+Bm6BpHuXX4CBfz40JSDmF/SAU2AbiP6x0DuwYQ9KOOwI+wo4bxFdEpgmoPY1IAZ0/7GY/3zV3JSc3edWzfNvTqjdv4BPDLlnYxHNROwAAAAASUVORK5CYII=",
        ["KeyPress"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABeUlEQVR42rXUPWsUQBAG4CcmHhIkRTQQjZUQrfxACSlt7BQUCyt7f4WRkJ+QKj/BMqWIoF3EwmBpYyMmEhMxCoKejoVzYbPuHRc0Lww7vDM7zO58jESE/4kjDW4Z6zha8ZexgWhIF2sw1gg4h0sYx+eCP4tpPMZrdJL/jtuY7xdwN8+fFf8tzwd4Wdm+YrHfk38UTi1MNbiJ+g9P4wXu4ktmeR1PcecgRek9+RfO4xE+YhRP0rZU3dka8E17ATcz4CucKhxv4FnqnYI7WQW8sqdFRClTEfE2/uBmZbsWg7EdEUYajT2aGXxo8LM4nn1XooP3eDdWNO1stsanrPRVHMMOnjfaqIlehtuYHOB3Ls83A3x2cKKX4SRWsVI5zeNhPrOHxWyxEvdxqyxKRMRCVQQRMZe2CymRXO23kLZ9kzIx5FQMNSmHsr52G/atIbm/JgXu5eeXa+li6uVuXOqzvvZNylpEdPtMwEZEnImImdRb6GaM5qT8E34DM8YcGhzhE8kAAAAASUVORK5CYII=",
        ["KeyRelease"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABbElEQVR42rWUQStEURTHf28wWUwWg4woUsSCJjXN1sYCiZ2NsvQtSD6FTyHFQiHKYmztWGtmgYmJlJ6OzbnTndN9M0+Nf53u63/OPfedc+7/RiJCN5EJcBNAKcAXgRogAYuBCkCv2TQMXAOTwDpw6vmmgAJwDtwDWeW/gU2gDICIOBsRkaq0YtXzryhX8jhne+prllwAHoBR4AX4VP4MWApUYTFge5jRhFvAJfADLANXQP4vQ3E9rDZ7ADt64oWaxXOAa9iEPvp0zQEfHu+GsAYMmT2L7RK6fvQY/k3X/YRq60kJj7Wsd8PfAnP657HxZbVtRKqUIjANfGlApIPp15Nv9ALPdkj45BK+dpjmjK6PbWLqwKArOQ+cAEcmqKw9y3ncAXBn4naBDV8porfdKqCkvnm11Eppue0dVJFKKf/yfDVSqiK1Ura1+f6ztGDUA3CY8HzhD6UiIrGEURORcREZ0+8QYs3RvNhdwy862BcccWprfwAAAABJRU5ErkJggg==",
        ["CleanUp"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABqklEQVR42q3VQWjPcRjH8edv0ygOHBxctFykiAM52pHmwNlh1zmpFUo5kOykHOS2kbSSk1JTix2n1JbSYu0ySRJJKzHt5eCz+vdv44f96lu/7/f5Pu/v8zyf5/f9tVDr+WzomB+qqtmq+lJV5/+JiPbxHNO45dfT12H/4+hceI1RtDCFF+j6H+BZfMduHMYyBtvsPRjCGLqbADdiFncyv40P2IZ+zGEpB51pAiwcww/swU4s4k1qOol9OegjtjcBFh7hfqL4lshOxXYEz3LAjSbAbgzHYREXsSnRjiXdaYwk/b2/Ax7FTJxGA9kc6CI+5aCBCDSPx2sB72XzVNKqpLmQ9YWIcx/vsBUnYzuxGnAmterCwQgA4ziX937swldci99E+renE9gXp4moDA/b7E/wKq11OWINpxTvVxTvrOGDgC7hQsAHYtuf+RBOZ98SrqcUq4rSm3SutDX5ZJv9blv0450Kr9U2VwPtxfE4D+JmIppL81fTL2UL3kbNbrwM9HPS7fmby2FlDAQynxRHsKPJbdNa48ZuVdXTqlquqqGqmm56v7bW+xfwE25DM71jv/l0AAAAAElFTkSuQmCC",
        ["Gesture"] = "iVBORw0KGgoAAAANSUhEUgAAABQAAAAUCAYAAACNiR0NAAABC0lEQVR42q2UvUoDQRRGz6pb2KSTCCKkSuEbWKaw8Q18F1sbtbfyASzSWaa1MSGdrxBsxR8Ug8dmFtZxksxu8sHlsvfOHGa+WW6hskltsWEtAu4Bl8AYmADXQDeLqMbRV2f+17N6lFj/J1LFB/VDPanVBuqb+tgU2AunuUosvgi9/jJg7OF+yE8hnwKDqHbQxMOu+qPehu9KqDehd9jUw6E6TwDn6n2bR0EdJ4Dnq2ApDysdJ2q9tv9hPeonrPKozZWXAat81gR4lwGcqkW8t0hMm23gEyiBuPkd6kXodYDXVcOhA+wssLysrA95N2falOtMqxTwJVwtZ/K+5wC/gGEGbBb7ByQfZS39Ahh+Xxma6+GwAAAAAElFTkSuQmCC"
    };
    private static readonly Dictionary<string, ImageBrush> EventIconMasks = new(StringComparer.Ordinal);

    internal static ImageBrush GetEventIconMask(string name)
    {
        string category = name switch
        {
            "User Event / Other" => "Other",
            "Pre Create" or "PreCreate" => "Create",
            "Key Press" => "KeyPress",
            "Key Release" => "KeyRelease",
            "Clean Up" => "CleanUp",
            _ => name
        };
        if (EventIconMasks.TryGetValue(category, out ImageBrush existing))
            return existing;
        if (!EventIconImageData.TryGetValue(category, out string base64))
            return null;
        var source = new BitmapImage();
        using (var stream = new MemoryStream(Convert.FromBase64String(base64)))
        {
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.StreamSource = stream;
            source.EndInit();
        }
        source.Freeze();
        var mask = new ImageBrush(source) { Stretch = Stretch.Uniform };
        mask.Freeze();
        EventIconMasks[category] = mask;
        return mask;
    }

    private sealed class EventSubtypeChoice
    {
        public string Name;
        public uint Subtype;
        public object Resource;
        public override string ToString() => Name ?? "";
    }
    internal sealed class EventSelection
    {
        public EventType Type;
        public uint Subtype;
        public bool HasSubtype;
    }

    private Button CreateObjectAddEventButton(UndertaleGameObject gameObject, UndertaleData data,
        Func<bool> isCurrent, Action changed)
    {
        var button = CreateInspectorButton("+ Add Event");
        button.ToolTip = "Create a new event for this object.";
        button.Margin = new Thickness(0, 0, 0, 5);
        button.IsEnabled = data?.Code != null && !data.IsYYC();
        bool IsCurrent() => data?.Code != null && !data.IsYYC() && ReferenceEquals(owner.Data, data) &&
            data.GameObjects.Contains(gameObject) && isCurrent();
        button.Click += async (_, _) =>
        {
            if (!IsCurrent() || await owner.SaveCodeChanges() == MainWindow.SaveResult.Error || !IsCurrent())
                return;
            EventSelection selection = select_event_to_add(owner, data, gameObject);
            if (selection == null || !IsCurrent())
                return;
            try
            {
                UndertaleCode code = gameObject.CreateOrOpenObjectDocument(selection.Type, selection.HasSubtype ? selection.Subtype : 0u, data);
                if (code == null)
                    return;
                owner.Project?.MarkAssetForExport(gameObject);
                owner.Project?.MarkAssetForExport(code);
                UndertaleCodeEditor.FillObjectDicts();
                owner.UpdateTree();
                changed?.Invoke();
                owner.ChangeSelection(code, true);
            }
            catch (Exception ex)
            {
                if (ex is AggregateException)
                    owner.CanSafelySave = false;
                MessageBoxExtensions.ShowMewMewDialog(owner, ex.GetType().Name + ": " + ex.Message, "Add Event Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        return button;
    }

    private FrameworkElement CreateInspectorEventLinks(UndertaleGameObject gameObject, UndertaleData data,
        Func<bool> isCurrent, Action changed)
    {
        var panel = new StackPanel();
        panel.Children.Add(CreateObjectAddEventButton(gameObject, data, isCurrent, changed));
        foreach (var slot in GetGameObjectLocalEventSlots(gameObject))
        {
            var link = CreateInspectorEventNameLink(event_label(slot.EventTypeIndex, slot.Event, data), slot.EventTypeIndex);
            if (slot.Code != null)
                link.MouseLeftButtonUp += (_, _) =>
                {
                    if (isCurrent() && data.Code?.Contains(slot.Code) == true &&
                        ReferenceEquals(FindExactGameObjectEvent(gameObject, (EventType)(uint)slot.EventTypeIndex, slot.EventSubtype), slot.Event) &&
                        slot.Event.Actions?.Any(action => ReferenceEquals(action?.CodeId, slot.Code)) == true)
                        owner.ChangeSelection(slot.Code, true);
                };
            panel.Children.Add(link);
        }
        return panel;
    }

    internal static ImageBrush GetEventTypeIcon(int eventTypeIndex) =>
        GetEventIconMask(((EventType)(uint)eventTypeIndex).ToString());

    internal static DataTemplate event_dropdown_template(int eventTypeIndex)
    {
        var label = new FrameworkElementFactory(typeof(TextBlock), "EventLabel");
        label.SetBinding(TextBlock.TextProperty, new Binding());
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var mask = GetEventTypeIcon(eventTypeIndex);
        if (mask != null)
        {
            var icon = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
            icon.SetValue(FrameworkElement.WidthProperty, 17.0);
            icon.SetValue(FrameworkElement.HeightProperty, 17.0);
            icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 5, 0));
            icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            icon.SetValue(UIElement.IsHitTestVisibleProperty, false);
            icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding(nameof(TextBlock.Foreground)) { ElementName = "EventLabel" });
            icon.SetValue(UIElement.OpacityMaskProperty, mask);
            row.AppendChild(icon);
        }
        row.AppendChild(label);
        return new DataTemplate { VisualTree = row };
    }

    internal static StackPanel event_label_content(string label, int eventTypeIndex)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        ImageBrush mask = GetEventTypeIcon(eventTypeIndex);
        if (mask != null)
        {
            var icon = new System.Windows.Shapes.Rectangle
            {
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                OpacityMask = mask,
                IsHitTestVisible = false
            };
            icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding(nameof(TextBlock.Foreground)) { Source = text });
            panel.Children.Add(icon);
        }
        panel.Children.Add(text);
        return panel;
    }

    private static Button CreateInspectorButton(string text)
    {
        var button = new ButtonDark { Content = text };
        button.Padding = new Thickness(8, 3, 8, 3);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.MinWidth = 150;
        return button;
    }

    private static void ApplyInspectorListBoxColors(ListBox listBox)
    {
        if (listBox == null)
            return;
        listBox.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        listBox.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        listBox.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        var palette = NativeTheme.current(Settings.Instance);
        var selectedBackground = new SolidColorBrush(palette.EditorSelection);
        var selectedText = new SolidColorBrush(palette.EditorSelectionText);
        if (selectedBackground.CanFreeze)
            selectedBackground.Freeze();
        if (selectedText.CanFreeze)
            selectedText.Freeze();
        listBox.Resources[SystemColors.HighlightBrushKey] = selectedBackground;
        listBox.Resources[SystemColors.HighlightTextBrushKey] = selectedText;
        listBox.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = selectedBackground;
        listBox.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = selectedText;
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 2, 4, 2)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));

        var mouseOver = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        mouseOver.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        style.Triggers.Add(mouseOver);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        selected.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        style.Triggers.Add(selected);
        listBox.ItemContainerStyle = style;
    }

    private static Border CreateInspectorEventNameLink(string label, int eventTypeIndex)
    {
        var result = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(6, 2, 6, 2),
            Cursor = Cursors.Hand,
            SnapsToDevicePixels = true,
            ToolTip = "Open in new tab",
            Child = event_label_content(label + " \u2197", eventTypeIndex)
        };
        result.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, SystemColors.ControlTextBrushKey);
        result.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
        result.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        result.MouseEnter += (_, _) =>
        {
            result.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlLightBrushKey);
            result.SetResourceReference(Border.BorderBrushProperty, SystemColors.HighlightBrushKey);
        };
        result.MouseLeave += (_, _) =>
        {
            result.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            result.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        };
        result.PreviewMouseLeftButtonDown += (_, _) =>
            result.SetResourceReference(Border.BackgroundProperty, SystemColors.HighlightBrushKey);
        result.PreviewMouseLeftButtonUp += (_, _) =>
            result.SetResourceReference(Border.BackgroundProperty,
                result.IsMouseOver ? SystemColors.ControlLightBrushKey : SystemColors.ControlBrushKey);
        return result;
    }

    private static List<GameObjectEventRelationshipSlot> GetGameObjectLocalEventSlots(UndertaleGameObject gameObject)
    {
        var result = new List<GameObjectEventRelationshipSlot>();
        if (gameObject?.Events == null)
            return result;
        for (int eventTypeIndex = 0; eventTypeIndex < gameObject.Events.Count; eventTypeIndex++)
        {
            var eventList = gameObject.Events[eventTypeIndex];
            if (eventList == null)
                continue;
            foreach (UndertaleGameObject.Event evt in eventList)
            {
                if (evt == null)
                    continue;
                UndertaleCode code = evt.Actions?.Select(action => action?.CodeId).FirstOrDefault(value => value != null);
                result.Add(new GameObjectEventRelationshipSlot
                {
                    Owner = gameObject,
                    EventTypeIndex = eventTypeIndex,
                    EventSubtype = evt.EventSubtype,
                    Event = evt,
                    Code = code
                });
            }
        }
        return result;
    }

    private sealed class GameObjectEventRelationshipSlot
    {
        public UndertaleGameObject Owner;
        public int EventTypeIndex;
        public uint EventSubtype;
        public UndertaleGameObject.Event Event;
        public UndertaleCode Code;
    }

    internal static EventSelection select_event_to_add(MainWindow owner, UndertaleData data, UndertaleGameObject gameObject)
    {
        if (data == null)
            return null;
        var categories = new List<EventCategoryChoice>
        {
            new() { Name = "Create", Type = EventType.Create, Mode = "simple" },
            new() { Name = "Destroy", Type = EventType.Destroy, Mode = "simple" },
            new() { Name = "Alarm", Type = EventType.Alarm, Mode = "alarm" },
            new() { Name = "Step", Type = EventType.Step, Mode = "step" },
            new() { Name = "Collision", Type = EventType.Collision, Mode = "collision" },
            new() { Name = "Keyboard", Type = EventType.Keyboard, Mode = "key" },
            new() { Name = "Mouse", Type = EventType.Mouse, Mode = "mouse" },
            new() { Name = "User Event / Other", Type = EventType.Other, Mode = "user" },
            new() { Name = "Other", Type = EventType.Other, Mode = "other" },
            new() { Name = "Draw", Type = EventType.Draw, Mode = "draw" },
            new() { Name = "Key Press", Type = EventType.KeyPress, Mode = "key" },
            new() { Name = "Key Release", Type = EventType.KeyRelease, Mode = "key" },
            new() { Name = "Clean Up", Type = EventType.CleanUp, Mode = "simple" },
            new() { Name = "Gesture", Type = EventType.Gesture, Mode = "gesture" },
            new() { Name = "Pre Create", Type = EventType.PreCreate, Mode = "simple" }
        };
        categories.RemoveAll(category => (int)category.Type >= gameObject.Events.Count || gameObject.Events[(int)category.Type] == null);
        if (categories.Count == 0)
            return null;
        foreach (EventCategoryChoice category in categories)
            category.IconMask = GetEventIconMask(category.Name);

        var window = new MewWindow
        {
            Title = "Add Event",
            Width = 620,
            Height = 520,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner
        };
        window.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);

        var root = new Grid { Margin = new Thickness(10) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var prompt = new TextBlock
        {
            Text = "What event are you creating?",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetColumnSpan(prompt, 3);
        root.Children.Add(prompt);

        var categoryPanel = new DockPanel();
        var categoryLabel = new TextBlock
        {
            Text = "Category",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5)
        };
        DockPanel.SetDock(categoryLabel, Dock.Top);
        categoryPanel.Children.Add(categoryLabel);
        var categoryList = new ListBox { ItemsSource = categories };
        var categoryTemplate = new DataTemplate(typeof(EventCategoryChoice));
        var categoryRow = new FrameworkElementFactory(typeof(StackPanel));
        categoryRow.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var categoryIcon = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
        categoryIcon.SetValue(FrameworkElement.WidthProperty, 17.0);
        categoryIcon.SetValue(FrameworkElement.HeightProperty, 17.0);
        categoryIcon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 0));
        categoryIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, SystemColors.ControlTextBrushKey);
        categoryIcon.SetBinding(UIElement.OpacityMaskProperty, new Binding(nameof(EventCategoryChoice.IconMask)));
        categoryRow.AppendChild(categoryIcon);
        var categoryText = new FrameworkElementFactory(typeof(TextBlock));
        categoryText.SetBinding(TextBlock.TextProperty, new Binding(nameof(EventCategoryChoice.Name)));
        categoryText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        categoryText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        categoryRow.AppendChild(categoryText);
        categoryTemplate.VisualTree = categoryRow;
        categoryList.ItemTemplate = categoryTemplate;
        categoryList.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        categoryList.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        categoryList.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        ApplyInspectorListBoxColors(categoryList);
        categoryPanel.Children.Add(categoryList);
        Grid.SetRow(categoryPanel, 1);
        Grid.SetColumn(categoryPanel, 0);
        root.Children.Add(categoryPanel);

        var subtypePanel = new DockPanel();
        var subtypeLabel = new TextBlock
        {
            Text = "Subtype",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5)
        };
        DockPanel.SetDock(subtypeLabel, Dock.Top);
        subtypePanel.Children.Add(subtypeLabel);
        var subtypeSearch = new TextBoxDark();
        subtypeSearch.Margin = new Thickness(0, 0, 0, 6);
        subtypeSearch.ToolTip = "Filter event choices";
        DockPanel.SetDock(subtypeSearch, Dock.Top);
        subtypePanel.Children.Add(subtypeSearch);
        var subtypeList = new ListBox();
        subtypeList.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        subtypeList.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        subtypeList.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        ApplyInspectorListBoxColors(subtypeList);
        subtypePanel.Children.Add(subtypeList);
        Grid.SetRow(subtypePanel, 1);
        Grid.SetColumn(subtypePanel, 2);
        root.Children.Add(subtypePanel);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var create = CreateInspectorButton("Create");
        create.MinWidth = 85;
        var cancel = CreateInspectorButton("Cancel");
        cancel.MinWidth = 85;
        cancel.Margin = new Thickness(6, 0, 0, 0);
        footer.Children.Add(create);
        footer.Children.Add(cancel);
        Grid.SetRow(footer, 2);
        Grid.SetColumnSpan(footer, 3);
        root.Children.Add(footer);

        var currentChoices = new List<EventSubtypeChoice>();
        void make_subtype_choices()
        {
            currentChoices.Clear();
            if (categoryList.SelectedItem is not EventCategoryChoice category)
            {
                subtypeList.ItemsSource = null;
                return;
            }
            switch (category.Mode)
            {
                case "simple":
                    currentChoices.Add(new EventSubtypeChoice { Name = category.Name, Subtype = 0 });
                    break;
                case "alarm":
                    for (uint i = 0; i < 12; i++)
                        currentChoices.Add(new EventSubtypeChoice { Name = "Alarm " + i, Subtype = i });
                    break;
                case "step":
                    AddEnumEventChoices<EventSubtypeStep>(currentChoices, value => FormatEventSubtype(value.ToString()));
                    break;
                case "collision":
                    for (int i = 0; i < data.GameObjects.Count; i++)
                    {
                        var obj = data.GameObjects[i];
                        if (obj != null)
                            currentChoices.Add(new EventSubtypeChoice { Name = obj.Name?.Content ?? "Object " + i, Subtype = (uint)i, Resource = obj });
                    }
                    currentChoices.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                    break;
                case "key":
                    AddEnumEventChoices<EventSubtypeKey>(currentChoices, value => FormatKeyEventName(value.ToString()));
                    break;
                case "mouse":
                    AddEnumEventChoices<EventSubtypeMouse>(currentChoices, value => FormatEventSubtype(value.ToString()));
                    break;
                case "user":
                    for (uint i = 0; i <= 16; i++)
                        currentChoices.Add(new EventSubtypeChoice { Name = "User Event " + i + " / Other " + (10 + i), Subtype = 10 + i });
                    break;
                case "other":
                    foreach (EventSubtypeOther value in Enum.GetValues(typeof(EventSubtypeOther)))
                    {
                        uint raw = Convert.ToUInt32(value);
                        if (raw >= 10 && raw <= 26)
                            continue;
                        if (currentChoices.Any(choice => choice.Subtype == raw))
                            continue;
                        currentChoices.Add(new EventSubtypeChoice { Name = FormatEventSubtype(value.ToString()), Subtype = raw });
                    }
                    break;
                case "draw":
                    AddEnumEventChoices<EventSubtypeDraw>(currentChoices, value => FormatEventSubtype(value.ToString()));
                    break;
                case "gesture":
                    AddEnumEventChoices<EventSubtypeGesture>(currentChoices, value => FormatEventSubtype(value.ToString()));
                    break;
            }
            if (gameObject != null)
                currentChoices.RemoveAll(choice => GameObjectHasExactEvent(gameObject, category.Type, choice.Subtype));
            ApplySubtypeFilter();
        }
        void ApplySubtypeFilter()
        {
            string query = (subtypeSearch.Text ?? "").Trim();
            var filtered = string.IsNullOrEmpty(query)
                ? currentChoices.ToList()
                : currentChoices.Where(choice => choice.Name?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            subtypeList.ItemsSource = null;
            subtypeList.ItemsSource = filtered;
            if (filtered.Count > 0)
                subtypeList.SelectedIndex = 0;
            create.IsEnabled = filtered.Count > 0;
        }
        categoryList.SelectionChanged += (_, _) => make_subtype_choices();
        subtypeSearch.TextChanged += (_, _) => ApplySubtypeFilter();
        categoryList.SelectedIndex = 0;

        EventSelection result = null;
        void Accept()
        {
            if (categoryList.SelectedItem is not EventCategoryChoice category)
                return;
            if (subtypeList.SelectedItem is not EventSubtypeChoice subtype)
                return;
            if (category.Type == EventType.Collision &&
                (subtype.Subtype >= data.GameObjects.Count || !ReferenceEquals(data.GameObjects[(int)subtype.Subtype], subtype.Resource)))
                return;
            result = new EventSelection
            {
                Type = category.Type,
                Subtype = subtype.Subtype,
                HasSubtype = category.Mode != "simple"
            };
            window.DialogResult = true;
            window.Close();
        }
        create.Click += (_, _) => Accept();
        cancel.Click += (_, _) =>
        {
            window.DialogResult = false;
            window.Close();
        };
        subtypeList.MouseDoubleClick += (_, _) => Accept();
        subtypeList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Accept();
                e.Handled = true;
            }
        };
        window.Content = root;
        window.ShowDialog();
        return result;
    }

    private static void AddEnumEventChoices<TEnum>(List<EventSubtypeChoice> target, Func<TEnum, string> nameSelector) where TEnum : struct, Enum
    {
        var seen = new HashSet<uint>();
        foreach (TEnum value in Enum.GetValues(typeof(TEnum)))
        {
            uint raw = Convert.ToUInt32(value);
            if (!seen.Add(raw))
                continue;
            target.Add(new EventSubtypeChoice { Name = nameSelector(value), Subtype = raw });
        }
    }

    internal static string event_label(int eventTypeIndex, UndertaleGameObject.Event evt, UndertaleData data)
    {
        EventType eventType = (EventType)(uint)eventTypeIndex;
        string typeName = Enum.IsDefined(typeof(EventType), eventType)
            ? eventType.ToString()
            : "Event " + eventTypeIndex;

        switch (eventType)
        {
            case EventType.Alarm:
                return "Alarm " + evt.EventSubtype;
            case EventType.Step:
                return FormatEventSubtype(evt.EventSubtypeStep.ToString());
            case EventType.Keyboard:
                return "Keyboard " + FormatKeyEventName(evt.EventSubtypeKey.ToString());
            case EventType.KeyPress:
                return "Key Press " + FormatKeyEventName(evt.EventSubtypeKey.ToString());
            case EventType.KeyRelease:
                return "Key Release " + FormatKeyEventName(evt.EventSubtypeKey.ToString());
            case EventType.Mouse:
                return "Mouse " + FormatEventSubtype(evt.EventSubtypeMouse.ToString());
            case EventType.Other:
                if (evt.EventSubtype >= 10 && evt.EventSubtype <= 26)
                    return "User Event " + (evt.EventSubtype - 10) + " / Other " + evt.EventSubtype;
                return FormatEventSubtype(evt.EventSubtypeOther.ToString());
            case EventType.Draw:
                return FormatEventSubtype(evt.EventSubtypeDraw.ToString());
            case EventType.Gesture:
                return "Gesture " + FormatEventSubtype(evt.EventSubtypeGesture.ToString());
            case EventType.Collision:
                if (data != null && evt.EventSubtype < data.GameObjects.Count)
                {
                    var other = data.GameObjects[(int)evt.EventSubtype];
                    if (other != null)
                        return "Collision with " + (other.Name?.Content ?? "object " + evt.EventSubtype);
                }
                return "Collision with object " + evt.EventSubtype;
            default:
                return typeName.Replace("CleanUp", "Clean Up").Replace("PreCreate", "Pre Create");
        }
    }

    private static string FormatKeyEventName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;
        if (value.StartsWith("Digit", StringComparison.OrdinalIgnoreCase) && value.Length > 5)
            return value[5..];
        return FormatEventSubtype(value);
    }

    private static string FormatEventSubtype(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;
        if (value.StartsWith("vk_", StringComparison.OrdinalIgnoreCase))
            value = value[3..];
        value = Regex.Replace(value, "([a-z0-9])([A-Z])", "$1 $2");
        return value.Replace("  ", " ").Trim();
    }

    private static UndertaleGameObject.Event FindExactGameObjectEvent(UndertaleGameObject gameObject, EventType type, uint subtype)
    {
        if (gameObject?.Events == null)
            return null;
        int index = checked((int)(uint)type);
        if (index < 0 || index >= gameObject.Events.Count)
            return null;
        return gameObject.Events[index]?.FirstOrDefault(evt => evt != null && evt.EventSubtype == subtype);
    }
    private static bool GameObjectHasExactEvent(UndertaleGameObject gameObject, EventType type, uint subtype)
        => FindExactGameObjectEvent(gameObject, type, subtype) != null;

}
