using System;
using System.Collections.Generic;
using System.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Resources
{
    public static class Loc
    {
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty UpperTextProperty =
            DependencyProperty.RegisterAttached("UpperText", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty ContentProperty =
            DependencyProperty.RegisterAttached("Content", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty UpperContentProperty =
            DependencyProperty.RegisterAttached("UpperContent", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty PlaceholderProperty =
            DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty HeaderProperty =
            DependencyProperty.RegisterAttached("Header", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty OnContentProperty =
            DependencyProperty.RegisterAttached("OnContent", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty OffContentProperty =
            DependencyProperty.RegisterAttached("OffContent", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static readonly DependencyProperty LabelProperty =
            DependencyProperty.RegisterAttached("Label", typeof(string), typeof(Loc), new PropertyMetadata(null, OnLocChanged));

        public static string GetText(DependencyObject obj) => (string)obj.GetValue(TextProperty);
        public static void SetText(DependencyObject obj, string value) => obj.SetValue(TextProperty, value);

        public static string GetUpperText(DependencyObject obj) => (string)obj.GetValue(UpperTextProperty);
        public static void SetUpperText(DependencyObject obj, string value) => obj.SetValue(UpperTextProperty, value);

        public static string GetContent(DependencyObject obj) => (string)obj.GetValue(ContentProperty);
        public static void SetContent(DependencyObject obj, string value) => obj.SetValue(ContentProperty, value);

        public static string GetUpperContent(DependencyObject obj) => (string)obj.GetValue(UpperContentProperty);
        public static void SetUpperContent(DependencyObject obj, string value) => obj.SetValue(UpperContentProperty, value);

        public static string GetPlaceholder(DependencyObject obj) => (string)obj.GetValue(PlaceholderProperty);
        public static void SetPlaceholder(DependencyObject obj, string value) => obj.SetValue(PlaceholderProperty, value);

        public static string GetHeader(DependencyObject obj) => (string)obj.GetValue(HeaderProperty);
        public static void SetHeader(DependencyObject obj, string value) => obj.SetValue(HeaderProperty, value);

        public static string GetOnContent(DependencyObject obj) => (string)obj.GetValue(OnContentProperty);
        public static void SetOnContent(DependencyObject obj, string value) => obj.SetValue(OnContentProperty, value);

        public static string GetOffContent(DependencyObject obj) => (string)obj.GetValue(OffContentProperty);
        public static void SetOffContent(DependencyObject obj, string value) => obj.SetValue(OffContentProperty, value);

        public static string GetLabel(DependencyObject obj) => (string)obj.GetValue(LabelProperty);
        public static void SetLabel(DependencyObject obj, string value) => obj.SetValue(LabelProperty, value);

        private static void OnLocChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ApplyAll(d);
        }

        private static string ResolveValue(string key, bool upper = false)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            var fallback = key;
            var val = AppResources.Get(key, fallback);
            if (upper && !string.IsNullOrEmpty(val))
                val = val.ToUpper();
            return val;
        }

        private static void ApplyAll(DependencyObject d)
        {
            if (d == null) return;

            var textKey = GetText(d);
            if (!string.IsNullOrEmpty(textKey))
                ApplyTextTarget(d, ResolveValue(textKey, upper: false));

            var upperTextKey = GetUpperText(d);
            if (!string.IsNullOrEmpty(upperTextKey))
                ApplyTextTarget(d, ResolveValue(upperTextKey, upper: true));

            var contentKey = GetContent(d);
            if (!string.IsNullOrEmpty(contentKey) && d is ContentControl cc1)
                cc1.Content = ResolveValue(contentKey, upper: false);

            var upperContentKey = GetUpperContent(d);
            if (!string.IsNullOrEmpty(upperContentKey) && d is ContentControl cc2)
                cc2.Content = ResolveValue(upperContentKey, upper: true);

            var placeholderKey = GetPlaceholder(d);
            if (!string.IsNullOrEmpty(placeholderKey))
            {
                var ph = ResolveValue(placeholderKey, upper: false);
                if (d is TextBox tb) tb.PlaceholderText = ph;
                else if (d is PasswordBox pb) pb.PlaceholderText = ph;
            }

            var headerKey = GetHeader(d);
            if (!string.IsNullOrEmpty(headerKey))
            {
                var hd = ResolveValue(headerKey, upper: false);
                if (d is TextBox tb) tb.Header = hd;
                else if (d is PasswordBox pb) pb.Header = hd;
                else if (d is ComboBox cb) cb.Header = hd;
                else if (d is ToggleSwitch ts) ts.Header = hd;
            }

            if (d is ToggleSwitch tsw)
            {
                var onKey = GetOnContent(d);
                if (!string.IsNullOrEmpty(onKey))
                    tsw.OnContent = ResolveValue(onKey, upper: false);
                else if (!(tsw.OnContent is string existingOn && existingOn.Length == 0))
                    tsw.OnContent = AppResources.Get("SwitchOn", "On");

                var offKey = GetOffContent(d);
                if (!string.IsNullOrEmpty(offKey))
                    tsw.OffContent = ResolveValue(offKey, upper: false);
                else if (!(tsw.OffContent is string existingOff && existingOff.Length == 0))
                    tsw.OffContent = AppResources.Get("SwitchOff", "Off");
            }

            var labelKey = GetLabel(d);
            if (!string.IsNullOrEmpty(labelKey) && d is AppBarButton abb)
                abb.Label = ResolveValue(labelKey, upper: false);
        }

        private static void ApplyTextTarget(DependencyObject d, string val)
        {
            if (d is TextBlock tb) tb.Text = val;
            else if (d is MenuFlyoutItem mfi) mfi.Text = val;
            else if (d is MenuFlyoutSubItem mfs) mfs.Text = val;
            else if (d is ToggleMenuFlyoutItem tmfi) tmfi.Text = val;
        }

        private static int _cultureEpoch = 1;

        public static int CurrentCultureEpoch => _cultureEpoch;

        private static readonly DependencyProperty AppliedEpochProperty =
            DependencyProperty.RegisterAttached("AppliedEpoch", typeof(int), typeof(Loc), new PropertyMetadata(0));

        public static void BumpCultureEpoch() => _cultureEpoch++;

        public static void MarkTreeUpToDate(DependencyObject root)
        {
            if (root != null) root.SetValue(AppliedEpochProperty, _cultureEpoch);
        }

        public static void RefreshTree(DependencyObject root)
        {
            if (root == null) return;
            if ((int)root.GetValue(AppliedEpochProperty) == _cultureEpoch) return;
            RefreshNode(root, new HashSet<DependencyObject>());
            root.SetValue(AppliedEpochProperty, _cultureEpoch);
        }

        private static void RefreshNode(DependencyObject node, HashSet<DependencyObject> visited)
        {
            if (node == null || !visited.Add(node)) return;

            ApplyAll(node);

            if (node is Page page && page.BottomAppBar is CommandBar bar)
            {
                foreach (var cmd in bar.PrimaryCommands.OfType<DependencyObject>())
                    RefreshNode(cmd, visited);
                foreach (var cmd in bar.SecondaryCommands.OfType<DependencyObject>())
                    RefreshNode(cmd, visited);
            }

            if (node is Button btn && btn.Flyout is MenuFlyout btnFlyout)
                RefreshMenuFlyout(btnFlyout.Items, visited);

            if (node is FrameworkElement fe && FlyoutBase.GetAttachedFlyout(fe) is MenuFlyout attachedFlyout)
                RefreshMenuFlyout(attachedFlyout.Items, visited);

            if (node is Pivot pivot)
            {
                foreach (var item in pivot.Items.OfType<DependencyObject>())
                    RefreshNode(item, visited);
            }

            if (node is PivotItem pivotItem && pivotItem.Content is DependencyObject pivotContent)
                RefreshNode(pivotContent, visited);

            if (node is ComboBox comboBox)
            {
                foreach (var item in comboBox.Items.OfType<DependencyObject>())
                    RefreshNode(item, visited);
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                RefreshNode(VisualTreeHelper.GetChild(node, i), visited);
        }

        private static void RefreshMenuFlyout(IList<MenuFlyoutItemBase> items, HashSet<DependencyObject> visited)
        {
            if (items == null) return;
            foreach (var item in items)
            {
                RefreshNode(item, visited);
                if (item is MenuFlyoutSubItem sub && sub.Items != null)
                    RefreshMenuFlyout(sub.Items, visited);
            }
        }
    }
}
