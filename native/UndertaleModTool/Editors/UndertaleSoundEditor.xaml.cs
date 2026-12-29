using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using UndertaleModLib.Models;

namespace UndertaleModTool
{
    public partial class UndertaleSoundEditor : DataUserControl
    {
        private UndertaleSound observed;

        public UndertaleSoundEditor()
        {
            InitializeComponent();
            SoundViewer.attach_editor(this, (Grid)Content, SoundViewerHost,
                () => (Application.Current?.MainWindow as MainWindow)?.Data,
                () => (Application.Current?.MainWindow as MainWindow)?.FilePath,
                (owner, message, title, image) => MessageBoxExtensions.ShowMewMewDialog(
                    owner, message, title, MessageBoxButton.OK, image));
            Loaded += (_, _) => observe_sound(DataContext as UndertaleSound);
            Unloaded += (_, _) => observe_sound(null);
            DataContextChanged += (_, e) =>
            {
                if (IsLoaded)
                    observe_sound(e.NewValue as UndertaleSound);
            };
        }

        private void observe_sound(UndertaleSound sound)
        {
            if (ReferenceEquals(observed, sound))
                return;
            if (observed != null)
                observed.PropertyChanged -= sound_changed;
            observed = sound;
            if (observed != null)
                observed.PropertyChanged += sound_changed;
        }

        private void sound_changed(object sender, PropertyChangedEventArgs e)
        {
            if (sender is not UndertaleSound sound)
                return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(observed, sound) ||
                    Application.Current?.MainWindow is not MainWindow main ||
                    main.Project == null || main.Data?.Sounds == null ||
                    !main.Data.Sounds.Contains(sound))
                    return;
                main.Project.MarkAssetForExport(sound);
            }));
        }
    }
}
