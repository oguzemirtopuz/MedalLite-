# MedalLite Audio (Android)

Düşük RAM ve pil tüketimli, **yalnızca ses** odaklı dairesel tampon (Ring Buffer) klip kaydedici.  
Samsung **Bixby / Yan Tuş** ile ekranı açmadan son 15 / 30 / 60 / 120 saniyelik sesi anında kaydeder.

## Özellikler

- **Dairesel Ses Tamponu (`AudioRingBufferService`):** `AudioRecord` ile sürekli dinler, yalnızca sabit RAM ayırır (48 kHz 16-bit mono, 30 sn ≈ **2.88 MB**).
- **İki Çıktı Formatı:**
  - **M4A (AAC-LC):** Küçük dosya boyutu (`MediaCodec` + `MediaMuxer`, hata olursa otomatik WAV'a düşer).
  - **WAV (PCM):** 0 ms gecikmeyle anında yazma.
- **Kayıt Konumu:** `Music/MedalLiteAudio/` (`MediaStore`, ek depolama izni gerektirmez).
- **Bixby / Yan Tuş Tetikleyicisi (`SaveClipActivity`):** Tamamen görünmez (`noHistory`, `excludeFromRecents`), ekranda açılmadan servise `ACTION_SAVE_CLIP` gönderip kısa çift titreşimle onay verir.
- **Klip Yönetimi (`MainActivity`):** Oynat/Durdur, yeniden adlandır, ★ favori işaretleme ve filtreleme, paylaş, sil.

## Kurulum ve Bixby Tuşu Atama (Samsung)

1. APK dosyasını telefona yükle (`app/build/outputs/apk/debug/app-debug.apk`).
2. Uygulamayı aç, **Mikrofon** ve (Android 13+) **Bildirim** izinlerini ver, **Başlat**'a bas.
3. Uygulama içi **Bixby** butonundan **Pil Ayarları → Pil → Kısıtlanmamış** seç ki sistem arka plan servisini kapatmasın.
4. **Samsung Ayarlar → Modlar ve Rutinler** (veya **Good Lock → RegiStar → Yan Tuş**) aç:
   - **Tetikleyici:** Yan/Bixby tuşuna basılı tut veya çift bas.
   - **Eylem:** *Uygulama aç* → **Klip Al** kısayolu (`SaveClipActivity`).
5. Artık tuşa bastığında uygulama açılmadan son ses klibi kaydedilir ve çift titreşim alırsın.

### Manuel Intent / Otomasyon (Tasker, MacroDroid vb.)

```text
Action:    com.oguzemirtopuz.medalliteaudio.ACTION_SAVE_CLIP
Component: com.oguzemirtopuz.medalliteaudio/.SaveClipActivity
```

## Yerel Derleme & Test

Gereksinimler: **JDK 17**, **Android SDK Platform 34** (`build-tools;34.0.0`).

```powershell
cd android\MedalLiteAudio
.\gradlew.bat testDebugUnitTest assembleDebug
```

Çıktı APK: `app\build\outputs\apk\debug\app-debug.apk`
