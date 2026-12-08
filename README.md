# Notch untuk Windows

Pil hitam ala Dynamic Island di tengah atas layar. Ringan: satu timer per detik, sisanya berbasis event Windows.

## Fitur (v1.8)
- **Mode mini (auto-hide, default)**: notch mengecil jadi garis tipis agar tab browser bisa diklik. Dorong kursor ke tepi atas & tahan ±0,35 dtk untuk membuka. Ukuran garis bisa diatur (default 180×10 px); strip menyala warna aksen saat lagu diputar.
- **Mode kecil** (jika auto-hide dimatikan): jam + CPU %. Saat lagu diputar: mini cover + equalizer.
- **Lirik lagu (subtitle)**: baris lirik berjalan mengikuti lagu (sumber: LRCLIB, lalu NetEase Cloud Music; lirik tanpa timing tetap tampil dengan waktu perkiraan). Lirik Jepang tampil dalam **romaji** (romaji resmi NetEase bila ada; jika tidak, kanji dibaca dengan penganalisis Jepang bawaan Windows). Saat diam notch menampilkan baris lirik yang sedang dinyanyikan; saat dibuka tampil di bawah progress lagu.
- **Cuaca**: suhu & kondisi di mode lebar (Open-Meteo; kota bisa diatur atau otomatis).
- **Efficiency mode otomatis**: aplikasi latar belakang (default: Telegram, Discord, Steam, HoYoPlay, Epic) dibuat hemat CPU saat tidak dipakai, normal lagi saat dibuka.
- **Profil Normal / Kerja / Game** (satu klik di notch): Kerja = tutup aplikasi non-kerja + mode Seimbang + optimasi RAM; Game = Opera & Telegram dihemat + mode Performa + optimasi RAM.
- **Jam di tengah** pada mode pil (bisa diatur).
- **Arahkan kursor / klik** → melebar: jam, hari, tanggal, baterai, ⚙ pengaturan, musik (cover, progress, ⏮ ⏯ ⏭), CPU (+suhu), RAM, baterai, kecepatan jaringan, suhu GPU, tombol mode daya, acara kalender berikutnya.
- **Notifikasi aplikasi** (Discord, Telegram, WhatsApp, …) muncul di notch. Butuh izin *Akses notifikasi* Windows.
- **Peringatan merah** jika CPU > 80% atau RAM > 90% selama 10 detik, lengkap dengan nama proses terberat.
- **Notif jaringan**: Wi-Fi/internet tersambung atau terputus.
- **Kalender**: tempel alamat iCal Google Calendar di Pengaturan → acara berikutnya + pengingat 10 menit.
- **Volume/kecerahan/charger** OSD, **scroll di notch** = volume.
- **Pengaturan** (tray › Pengaturan…, atau ikon ⚙): posisi atas (kiri/tengah/kanan) atau **samping kiri/kanan** (garis tegak di tepi layar, posisi naik/turun bisa diatur), ukuran, transparansi, warna aksen, nyala/mati tiap fitur. Disimpan di `%APPDATA%\Notch\settings.json`.
- **⚡ Optimasi RAM** (tombol di notch, mode dalam, bisa diklik berulang): merapikan memori semua aplikasi. Dengan **mode admin** (Pengaturan) juga mengosongkan memori proses sistem + cache memori, seperti Advanced SystemCare/RAMMap. Autostart mode admin memakai Task Scheduler (tanpa dialog UAC tiap login). Optimasi otomatis saat RAM di atas batas (default 30%), maksimal tiap 5 menit, dengan penundaan bertahap jika RAM memang dipakai.
- **Tutup proses berat** langsung dari peringatan CPU (klik dua kali untuk konfirmasi; proses sistem dilindungi).
- Sembunyi otomatis saat game/video layar penuh.

## Optimasi
- Jendela Notch selalu dipaskan ke ukuran pil (bukan area transparan besar) → jauh lebih ringan digambar Windows.
- Animasi maksimal 40 fps; Notch berjalan dengan prioritas rendah.
- Suhu (WMI) dibaca tiap ±8 detik saja saat terbuka; notifikasi dicek tiap 3 detik; efficiency mode hanya dicek saat aplikasi aktif berganti.
- Satu timer (2 dtk saat kecil, 1 dtk saat lebar); berhenti total saat layar penuh.
- Suhu, jaringan, mode daya hanya dibaca saat notch terbuka. Suhu GPU default hanya saat dicas (supaya GPU tidak terbangun saat pakai baterai).
- Pencarian proses terberat hanya jalan saat CPU/RAM memang tinggi.
- Musik, volume, kecerahan, baterai, jaringan, jendela aktif: event dari Windows.
- ReadyToRun, GC hemat memori, working set dirapikan setelah notch mengecil.

## Update otomatis
Setiap build membuat GitHub Release `vX.Y.Z` berisi installer. Notch mengecek rilis terbaru 30 detik setelah dibuka lalu tiap 6 jam: muncul tombol **Update** di notch, atau langsung terpasang jika *Update otomatis* menyala (Pengaturan › Update). **Naikkan `<Version>` di NotchApp.csproj setiap rilis baru.**

## Installer
GitHub Actions membuat **Notch-Setup-x.y.z.exe** (artifact *Notch-Setup*): pasang ke `%LOCALAPPDATA%\Programs\Notch` tanpa admin, shortcut Start Menu, opsi jalan otomatis & ikon Desktop, uninstall lewat Settings › Apps. Versi tanpa install ada di artifact *Notch-portable*.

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
