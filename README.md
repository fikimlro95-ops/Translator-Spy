# LensaTerjemah (Translator Spy)

Aplikasi overlay mengambang ringan untuk **Windows 10 (versi 2004+)** dan **Windows 11** yang menangkap teks di layar di belakang kotak, membacanya dengan **Windows native OCR (`Windows.Media.Ocr`)**, lalu menampilkan terjemahannya **persis di posisi teks aslinya** (gaya Google Lens).

Dibangun dengan **C# (WPF + Win32 + WinRT)** dan dikompilasi menggunakan compiler bawaan Windows (`csc.exe`) — **tanpa perlu mengunduh SDK/Build Tools tambahan (0 MB download)** dan hampir **0% CPU saat diam**.

---

## Fitur Utama

- **Overlay Transparan & Selalu di Atas:** Jendela tanpa border, bisa digeser dan diubah ukurannya dari tepi/sudut, lengkap dengan toolbar ringkas.
- **Tampilan In-Place (Gaya Google Lens):** Hasil terjemahan muncul tepat di atas posisi teks aslinya dengan latar kaca gelap transparan tipis, ukuran font *auto-fit*, anti-tindih antar-box, bisa **blok/salin sebagian teks (`Ctrl+C`)**, dan hover untuk melihat teks asli. Kepekatan latar & skala ukuran font bisa diatur lewat slider di Pengaturan.
- **Anti Self-Capture (`WDA_EXCLUDEFROMCAPTURE`):** Menggunakan `SetWindowDisplayAffinity` sehingga bingkai dan toolbar overlay tidak ikut tertangkap saat tangkap layar.
- **DPI Per-Monitor V2 & Multi-Monitor:** Koordinat piksel fisik akurat di layar dengan skala 100%–200%, 4K, maupun konfigurasi dua monitor.
- **3 Pilihan Mesin Terjemahan + Auto-Fallback & Cache:**
  1. **Google AI Studio (Gemini)** — memakai API key dari [aistudio.google.com](https://aistudio.google.com/apikey) dengan deteksi otomatis model Flash yang aktif + **auto-fallback otomatis ke Gratis** jika terkena limit `429`.
  2. **Gratis (Tanpa API Key)** — langsung jalan tanpa perlu mendaftar atau mengisi API key.
  3. **DeepL API v2** — mendukung akun DeepL Free (`:fx`) maupun Pro.
  - Dilengkapi **Cache RAM (80 entri terakhir)** agar terjemahan ulang di layar yang sama tampil instan (`0 ms`) dan hemat kuota.
- **Hotkey Global, Snip Area & System Tray:**
  - **Tekan `T` dua kali (`T+T`)** — Langsung aktifkan / perbarui terjemahan **layar penuh** (dilengkapi jeda pintar anti salah pencet saat sedang mengetik kata seperti *"letter"* / *"setting"*).
  - **Tekan `S` dua kali (`S+S`)** — Bersihkan hasil terjemahan dan sembunyikan overlay kembali ke Standby (bisa juga pakai `Esc`).
  - **`Ctrl+Shift+S`** — Mode **Pilih Area Cepat (*Snip-to-Translate*)** seperti `Win+Shift+S`: seret kotak di bagian layar mana pun untuk menerjemahkan area tersebut saja.
  - **`Ctrl+Shift+T`** — Tangkap & terjemahkan (mode layar penuh maupun mode kotak).
  - **`Ctrl+Shift+L`** — Toggle **Mode Kunci (klik tembus / `WS_EX_TRANSPARENT`)** pada mode kotak.
  - **Single-Instance (`Mutex`)** & **Run at Startup** (centang di Pengaturan agar otomatis jalan saat Windows nyala).
- **Aman & Tidak Membekukan UI:** OCR dan permintaan jaringan berjalan asinkron di latar belakang. API key disimpan lokal di `%APPDATA%\LensaTerjemah\config.json` (tidak pernah ditulis di kode sumber).

---

## Persyaratan Sistem

- **Windows 10 versi 2004 (build 19041) ke atas** atau **Windows 11** (64-bit).
- Paket bahasa OCR Windows terpasang untuk bahasa sumber yang ingin dibaca (*Settings → Time & language → Language & region → Add a language*).

---

## Cara Build & Jalankan

Tidak perlu menginstal Visual Studio, .NET SDK, atau dependensi eksternal apa pun.

1. Clone repositori ini:
   ```powershell
   git clone https://github.com/fikimlro95-ops/Translator-Spy.git
   cd Translator-Spy
   ```
2. Jalankan `build.bat` (double-click atau lewat PowerShell):
   ```powershell
   .\build.bat
   ```
3. Jalankan hasil kompilasi `LensaTerjemah.exe`:
   ```powershell
   Start-Process .\LensaTerjemah.exe
   ```

---

## Cara Penggunaan

1. **Atur Mesin Terjemahan:** Klik tombol **`⚙`** di toolbar (atau klik ikon biru di System Tray → **Pengaturan...**).
   - Pilih **Gratis (Tanpa API Key)** untuk langsung pakai, **atau**
   - Pilih **Google AI Studio (Gemini)** / **DeepL** lalu masukkan API key Anda dan klik **Simpan**.
2. **Pilih Bahasa:** Atur bahasa asal → tujuan di dropdown toolbar (`Auto`, `EN`, `JA`, `ZH`, `KO`, `ID`).
3. **Terjemahkan:** Posisikan kotak di atas teks, lalu tekan **`Ctrl+Shift+T`** (atau klik **Terjemah**).
4. **Kunci / Klik Tembus:** Tekan **`Ctrl+Shift+L`** agar klik & scroll menembus kotak ke aplikasi/game di belakangnya. Tekan lagi untuk membuka kunci.
5. **Bersihkan Overlay:** Tekan **`Esc`** atau klik **Bersih**.

---

## Struktur Proyek

```text
├── Program.cs               # UI WPF transparan, Canvas in-place overlay, hotkey global & System Tray
├── Win32Helper.cs           # P/Invoke Win32 (WDA_EXCLUDEFROMCAPTURE, DPI V2, klik-tembus, tangkap layar)
├── OcrService.cs            # Integrasi Windows.Media.Ocr (WinRT) & pengelompokan blok teks
├── ConfigAndTranslate.cs    # Pengelola config.json & klien terjemahan (Gemini, Google Gratis, DeepL)
├── build.bat                # Script kompilasi 1-klik memakai csc.exe bawaan Windows
└── README.md
```
