using System.Windows;
using ImageViewer.Services;

namespace ImageViewer;

public partial class MainWindow
{
    private readonly UpdateService updates = new();
    private readonly CancellationTokenSource updateLifetime = new();
    private bool checkingUpdates;

    private async void Updates_Click(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(true);

    private async Task CheckUpdatesAsync(bool interactive)
    {
        if (checkingUpdates || updateLifetime.IsCancellationRequested) return;
        checkingUpdates = true;
        UpdateButton.IsEnabled = false;
        string? work = null;
        bool helperStarted = false;
        try
        {
            UpdateButton.ToolTip = "Перевірка оновлень…";
            if (interactive) model.Status = "Перевірка оновлень…";
            var release = await updates.CheckAsync(updateLifetime.Token);
            UpdateButton.ToolTip = release is null
                ? $"Версія {UpdateService.CurrentVersion} — оновлень немає"
                : $"Доступна версія {release.Version}. Натисніть, щоб оновити";
            if (!interactive)
            {
                if (release is not null) model.Status = $"Доступна версія {release.Version}. Натисніть «Перевірити оновлення» на верхній панелі.";
                return;
            }
            model.Status = release is null ? $"Встановлено актуальну версію {UpdateService.CurrentVersion}."
                : $"Доступна версія {release.Version}.";
            if (release is null)
            {
                MessageBox.Show(this, $"Встановлено актуальну версію {UpdateService.CurrentVersion}.",
                    "Оновлення", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!UpdateService.CanInstall)
            {
                MessageBox.Show(this, $"Доступна версія {release.Version}. Автооновлення працює в portable-збірці Windows x64.",
                    "Оновлення", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(this, $"Доступна версія {release.Version} (поточна — {UpdateService.CurrentVersion}).\n\n" +
                "Завантажити й оновити? Програма перезапуститься; налаштування збережуться.",
                "Оновлення", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            model.Status = "Завантаження оновлення…";
            var progress = new Progress<int>(percent =>
            {
                if (updateLifetime.IsCancellationRequested) return;
                model.Status = $"Завантаження оновлення: {percent}%";
                UpdateButton.ToolTip = model.Status;
            });
            work = await updates.PrepareAsync(release, progress, updateLifetime.Token);
            updateLifetime.Token.ThrowIfCancellationRequested();
            if (model.IsSorting)
                throw new InvalidOperationException("Дочекайтеся завершення файлової операції та повторіть оновлення.");
            UpdateButton.ToolTip = "Встановлення оновлення…";
            IsEnabled = false;
            await updates.StartInstallerAsync(work, updateLifetime.Token);
            helperStarted = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            if (!updateLifetime.IsCancellationRequested && interactive)
            {
                model.Status = "Не вдалося перевірити оновлення: перевищено час очікування.";
                MessageBox.Show(this, "Перевірка тривала надто довго. Спробуйте пізніше.", "Оновлення");
            }
        }
        catch (Exception ex)
        {
            UpdateButton.ToolTip = "Не вдалося оновити. Натисніть, щоб повторити";
            if (interactive && !updateLifetime.IsCancellationRequested)
            {
                model.Status = "Не вдалося оновити програму.";
                MessageBox.Show(this, $"Не вдалося оновити програму.\n{ex.Message}", "Оновлення",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            if (work is not null && !helperStarted && !System.IO.File.Exists(System.IO.Path.Combine(work, "update.log")))
                UpdateService.DeleteWorkDirectory(work);
            checkingUpdates = false;
            UpdateButton.IsEnabled = true;
            IsEnabled = true;
        }
    }
}
