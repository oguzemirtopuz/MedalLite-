using System.IO;
using System.Media;

namespace MedalLite.Services;

// Klip ve ekran görüntüsü alma ses efektlerini oynatır
public static class SoundService
{
    private static readonly string AssetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");

    public static void PlayClipSaved() => PlayWav("clip_sound.wav");

    public static void PlayScreenshotTaken() => PlayWav("screenshot_sound.wav");

    private static void PlayWav(string fileName)
    {
        Task.Run(() =>
        {
            try
            {
                var path = Path.Combine(AssetsDir, fileName);
                if (!File.Exists(path)) return;
                using var player = new SoundPlayer(path);
                player.PlaySync();
            }
            catch
            {
                // Ses cihazı meşgulse veya dosya yoksa uygulama akışı bozulmasın
            }
        });
    }
}
