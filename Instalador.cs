// Instalador de Control de gastos: un solo .exe que lleva dentro ControlGastos.exe y ningún dato.
// Instala para el usuario actual, sin administrador, en %LOCALAPPDATA%\Programs\ControlGastos
// (carpeta donde la app puede actualizarse sola). La versión (clase Ver) la genera Compilar.ps1.
// Sin ventanas:  Instalador-ControlGastos-VN.exe /silencioso [/sinescritorio]
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Instalador de Control de gastos")]
[assembly: AssemblyProduct("Control de gastos")]

namespace ControlGastosInstalador
{
    static class Setup
    {
        const string Nombre = "Control de gastos";
        const string Clave = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ControlGastos";
        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ControlGastos"); } }
        public static string Exe { get { return Path.Combine(Dir, "ControlGastos.exe"); } }

        public static string VersionInstalada()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Clave))
                    return k == null || !File.Exists(Exe) ? null : k.GetValue("DisplayVersion") as string;
            }
            catch { return null; }
        }

        static void Acceso(Environment.SpecialFolder carpeta)
        {
            string lnk = Path.Combine(Environment.GetFolderPath(carpeta), Nombre + ".lnk");
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            try
            {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                Type st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { Exe });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Dir });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { Exe + ",0" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                Marshal.FinalReleaseComObject(sc);
            }
            finally { Marshal.FinalReleaseComObject(sh); }
        }

        // null si todo salió bien, o el motivo del error
        public static string Instalar(bool escritorio)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("ControlGastos"))
                {
                    string ruta = null;
                    try { ruta = p.MainModule.FileName; } catch { }
                    if (!string.Equals(ruta, Exe, StringComparison.OrdinalIgnoreCase)) continue;
                    p.CloseMainWindow();   // sin forzar: podría haber un abono a medio escribir
                    if (!p.WaitForExit(12000)) return "Control de gastos está abierto. Ciérralo y vuelve a intentarlo.";
                }
                Directory.CreateDirectory(Dir);
                long tam;
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ControlGastos.exe"))
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    tam = ms.Length;
                    for (int i = 0; ; i++)
                    {
                        try { File.WriteAllBytes(Exe, ms.ToArray()); break; }
                        catch (IOException) { if (i == 7) throw; Thread.Sleep(500); }
                    }
                }
                Acceso(Environment.SpecialFolder.Programs);
                if (escritorio) Acceso(Environment.SpecialFolder.DesktopDirectory);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Clave))
                {
                    k.SetValue("DisplayName", Nombre);
                    k.SetValue("DisplayVersion", Ver.V);
                    k.SetValue("Publisher", Nombre);
                    k.SetValue("InstallLocation", Dir);
                    k.SetValue("DisplayIcon", Exe + ",0");
                    k.SetValue("UninstallString", "\"" + Exe + "\" /desinstalar");
                    k.SetValue("QuietUninstallString", "\"" + Exe + "\" /desinstalar /silencioso");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)Math.Max(1, tam / 1024), RegistryValueKind.DWord);
                }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    class SetupForm : Form
    {
        readonly CheckBox chkEsc = new CheckBox(), chkAbrir = new CheckBox();
        readonly Button btn = new Button(), cancelar = new Button();
        readonly Label estado = new Label();
        static readonly Color Tinta = Color.FromArgb(28, 36, 48), Gris = Color.FromArgb(104, 115, 132), Azul = Color.FromArgb(37, 99, 235);

        Label L(string t, float tam, Color c, FontStyle e, int x, int y, int w, int h, Control padre)
        {
            Label l = new Label(); l.Text = t; l.ForeColor = c; l.Font = new Font("Segoe UI", tam, e); l.BackColor = Color.Transparent;
            l.SetBounds(x, y, w, h); padre.Controls.Add(l); return l;
        }

        void Boton(Button b, string t, bool principal, int x)
        {
            b.Text = t; b.FlatStyle = FlatStyle.Flat; b.Font = new Font("Segoe UI", 9.75f, FontStyle.Bold); b.Cursor = Cursors.Hand;
            b.BackColor = principal ? Azul : Color.White; b.ForeColor = principal ? Color.White : Tinta;
            b.FlatAppearance.BorderColor = principal ? Azul : Color.FromArgb(205, 212, 223);
            b.SetBounds(x, 262, 120, 36); Controls.Add(b);
        }

        void Casilla(CheckBox c, string t, int y)
        {
            c.Text = t; c.Checked = true; c.ForeColor = Tinta; c.Font = new Font("Segoe UI", 9.75f); c.SetBounds(26, y, 420, 26); Controls.Add(c);
        }

        public SetupForm()
        {
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Instalar Control de gastos V" + Ver.V;
            ClientSize = new Size(480, 316); BackColor = Color.FromArgb(242, 244, 248);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel h = new Panel(); h.SetBounds(0, 0, 480, 76); h.BackColor = Color.FromArgb(24, 33, 52); Controls.Add(h);
            L("Control de gastos", 16f, Color.White, FontStyle.Bold, 22, 10, 400, 34, h);
            L("Versión " + Ver.V, 9.75f, Color.FromArgb(170, 184, 208), FontStyle.Regular, 25, 44, 400, 22, h);

            string prev = Setup.VersionInstalada();
            L(prev == null ? "Se instalará para tu usuario de Windows. No necesita administrador."
                : prev == Ver.V ? "Ya tienes esta versión. Se volverá a instalar y tus datos se conservan."
                : "Tienes la versión " + prev + ". Se cambiará por la " + Ver.V + " y tus datos se conservan.",
                9.75f, Tinta, FontStyle.Regular, 24, 92, 432, 24, this);
            Label c = L("Carpeta: " + Setup.Dir, 8.5f, Gris, FontStyle.Regular, 24, 118, 432, 20, this); c.AutoEllipsis = true;
            Casilla(chkEsc, "Crear acceso directo en el escritorio", 150);
            Casilla(chkAbrir, "Abrir Control de gastos al terminar", 178);
            estado.Font = new Font("Segoe UI", 9f); estado.ForeColor = Gris; estado.SetBounds(24, 218, 432, 36); Controls.Add(estado);
            Boton(btn, "Instalar", true, 208); Boton(cancelar, "Cancelar", false, 336);
            cancelar.Click += delegate { Close(); };
            btn.Click += delegate { Instalar(); };
            AcceptButton = btn;
        }

        void Instalar()
        {
            btn.Enabled = cancelar.Enabled = false; estado.ForeColor = Gris; estado.Text = "Instalando…";
            bool esc = chkEsc.Checked;
            Thread t = new Thread(delegate()
            {
                string err = Setup.Instalar(esc);
                BeginInvoke((MethodInvoker)delegate
                {
                    btn.Enabled = cancelar.Enabled = true;
                    if (err != null) { estado.ForeColor = Color.FromArgb(214, 48, 49); estado.Text = "No se pudo instalar: " + err; return; }
                    if (chkAbrir.Checked) try { Process.Start(Setup.Exe); } catch { }
                    else MessageBox.Show(this, "Control de gastos V" + Ver.V + " quedó instalado.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Close();
                });
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            bool sil = false, esc = true;
            foreach (string a in args)
            {
                if (a.ToLowerInvariant() == "/silencioso") sil = true;
                else if (a.ToLowerInvariant() == "/sinescritorio") esc = false;
            }
            if (sil) return Setup.Instalar(esc) == null ? 0 : 1;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }
    }
}
