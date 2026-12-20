using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

public partial class KeymapWindow : Window
{
    private GameLoopKeymapDocument? _document;
    private string? _sourcePath;
    private bool _hasUnsavedChanges;

    public KeymapWindow()
    {
        InitializeComponent();
        KeyCombo.ItemsSource = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
            .Select(character => character.ToString()).ToArray();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard())
            return;
        var dialog = new OpenFileDialog
        {
            Filter = "GameLoop tuş düzeni (*.txt;*.xml)|*.txt;*.xml|Tüm dosyalar|*.*"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            GameLoopKeymapDocument document =
                GameLoopKeymapDocument.Load(dialog.FileName);
            _document = document;
            _sourcePath = dialog.FileName;
            _hasUnsavedChanges = false;
            EntriesList.ItemsSource = document.Entries;
            BackupButton.IsEnabled = true;
            SaveButton.IsEnabled = true;
            StatusText.Text = $"Dosya açıldı: {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or System.Xml.XmlException or ArgumentException)
        {
            MessageBox.Show(this, $"Dosya açılamadı: {ex.Message}",
                "Tuş düzeni", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void EntriesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var entry = EntriesList.SelectedItem as KeymapEntry;
        KeyCombo.IsEnabled = entry?.IsEditable == true;
        ChangeButton.IsEnabled = entry?.IsEditable == true;
        KeyCombo.SelectedItem = entry?.IsEditable == true ? entry.Key : null;
    }

    private void ChangeKey_Click(object sender, RoutedEventArgs e)
    {
        if (EntriesList.SelectedItem is not KeymapEntry entry
            || !entry.IsEditable || KeyCombo.SelectedItem is not string key)
            return;
        if (entry.Key == key)
            return;
        entry.Key = key;
        entry.Apply();
        _hasUnsavedChanges = true;
        EntriesList.Items.Refresh();
        StatusText.Text = $"Tuş {key} olarak değiştirildi; kopyayı kaydedin.";
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (_sourcePath is null)
            return;
        var dialog = CreateSaveDialog("Orijinal tuş düzenini yedekle");
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            File.Copy(_sourcePath, dialog.FileName, overwrite: false);
            StatusText.Text = $"Orijinal yedeklendi: {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException)
        {
            MessageBox.Show(this, $"Yedek oluşturulamadı: {ex.Message}",
                "Tuş düzeni", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _sourcePath is null)
            return;
        var dialog = CreateSaveDialog("Düzenlenmiş tuş düzenini kaydet");
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            _document.SaveCopy(_sourcePath, dialog.FileName);
            _hasUnsavedChanges = false;
            StatusText.Text = $"Kopya kaydedildi: {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or InvalidOperationException or ArgumentException)
        {
            MessageBox.Show(this, $"Kopya kaydedilemedi: {ex.Message}",
                "Tuş düzeni", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static SaveFileDialog CreateSaveDialog(string title) => new()
    {
        Title = title,
        Filter = "GameLoop tuş düzeni (*.txt)|*.txt|XML (*.xml)|*.xml",
        OverwritePrompt = false
    };

    private bool ConfirmDiscard() => !_hasUnsavedChanges ||
        MessageBox.Show(this, "Kaydedilmemiş değişiklikler kaybolacak. Devam edilsin mi?",
            "Tuş düzeni", MessageBoxButton.YesNo, MessageBoxImage.Warning)
        == MessageBoxResult.Yes;

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        e.Cancel = !ConfirmDiscard();
    }
}
