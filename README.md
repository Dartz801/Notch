# Notch untuk Windows

Pil hitam ala Dynamic Island di tengah atas layar. Ringan: satu timer per detik, sisanya berbasis event Windows.

## Fitur (v1.1)
- **Ringkas**: jam + CPU %. Saat lagu diputar: mini cover + equalizer animasi.
- **Arahkan kursor / klik** → melebar: jam, hari, tanggal, baterai, lagu (cover, judul, artis, progress, ⏮ ⏯ ⏭), bar CPU / RAM / baterai.
- **Warna aksen** mengikuti cover lagu.
- **Volume & kecerahan**: notch menampilkan level saat berubah. **Scroll di atas notch** = atur volume.
- **Colok/cabut charger**: notifikasi status baterai.
- **Otomatis sembunyi** saat game atau video layar penuh (berbasis event).
- **Ikon tray**: "Jalan otomatis saat Windows mulai", atau Keluar.

## Optimasi
- Satu timer (2 dtk saat kecil, 1 dtk saat lebar); tidak menghitung apa pun saat layar penuh.
- Musik, volume, kecerahan, baterai, jendela aktif: semuanya event dari Windows, tanpa polling.
- Animasi equalizer dibatasi 24 fps dan berhenti saat lagu dijeda.
- ReadyToRun (tanpa JIT saat start), GC hemat memori, working set dirapikan setelah notch mengecil.

## Build lewat GitHub Actions
1. Buat repo baru di GitHub (misal `notch`), lalu dari folder ini:
   ```
   git init
   git add .
   git commit -m "Notch v1"
   git branch -M main
   git remote add origin https://github.com/<akun>/notch.git
   git push -u origin main
   ```
2. Buka tab **Actions** → run "Build Notch" → unduh artifact **Notch-win-x64** → ekstrak → jalankan `Notch.exe`.

Build manual (perlu .NET 8 SDK):
```
dotnet publish NotchApp/NotchApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out
```

## Catatan
- Windows SmartScreen akan memperingatkan karena .exe tidak ditandatangani: klik **More info → Run anyway**.
- Pop-up volume bawaan Windows tetap muncul; notch hanya menambah tampilan.
- Kecerahan hanya untuk layar laptop (monitor eksternal umumnya tidak mengirim event).

©2026 Yudha Prastyo
