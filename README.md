# Notch untuk Windows

Pil hitam ala Dynamic Island di tengah atas layar. Ringan: satu timer per detik, sisanya berbasis event Windows.

## Fitur
- **Ringkas**: jam, ikon musik (hijau saat lagu diputar), CPU %.
- **Arahkan kursor** → melebar: jam + tanggal, lagu yang sedang diputar (cover, judul, artis, ⏮ ⏯ ⏭), bar CPU / RAM / baterai.
- **Volume & kecerahan**: notch melebar sebentar menampilkan level saat kamu mengubahnya.
- **Otomatis sembunyi** saat game atau video layar penuh.
- **Ikon tray**: centang "Jalan otomatis saat Windows mulai", atau Keluar.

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
