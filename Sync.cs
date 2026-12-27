using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ControlGastos
{
    // ------------------------------------------------------------------ Mezcla de dos copias de los datos
    // Las mismas reglas están en android/.../Datos.kt; casos.txt comprueba que las dos den igual.
    //  - cada concepto y abono tiene un Id al azar y Mod (última modificación): gana el más reciente
    //  - lo borrado queda anotado en Borrados y gana siempre
    static class Mezcla
    {
        const char S = '\u001f';

        static string N(long v) { return v.ToString(CultureInfo.InvariantCulture); }

        public static string Clave(Concepto c)
        {
            return string.Join(S.ToString(), new string[] { "C", N(c.Id), c.Nombre ?? "", c.EsDeuda ? "1" : "0", N(c.Inicial), N(c.Q15), N(c.Q30),
                c.Vence ?? "", c.Creada ?? "", c.Nota ?? "", N(c.Alta), N(c.Mod) });
        }

        public static string Clave(Abono a)
        {
            return string.Join(S.ToString(), new string[] { "A", N(a.Id), N(a.ConceptoId), a.Fecha ?? "", N(a.Valor), a.Tipo ?? "", a.Nota ?? "", N(a.Alta), N(a.Mod) });
        }

        // Texto igual para dos copias con el mismo contenido, sin importar el orden
        public static string Canon(Datos d)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("I").Append(S).Append(N(d.IngresoQ15)).Append(S).Append(N(d.IngresoQ30)).Append(S).Append(N(d.IngresoMod)).Append('\n');
            foreach (Concepto c in d.Conceptos.OrderBy(x => x.Id)) sb.Append(Clave(c)).Append('\n');
            foreach (Abono a in d.Abonos.OrderBy(x => x.Id)) sb.Append(Clave(a)).Append('\n');
            foreach (int b in d.Borrados.Distinct().OrderBy(x => x)) sb.Append("B").Append(S).Append(N(b)).Append('\n');
            return sb.ToString();
        }

        static bool Gana(long modA, string claveA, long modB, string claveB)
        {
            return modA != modB ? modA > modB : string.CompareOrdinal(claveA, claveB) >= 0;
        }

        public static Datos Unir(Datos a, Datos b)
        {
            Datos r = new Datos();
            HashSet<int> borr = new HashSet<int>(a.Borrados.Concat(b.Borrados));
            Dictionary<int, Concepto> cs = new Dictionary<int, Concepto>();
            foreach (Concepto c in a.Conceptos.Concat(b.Conceptos))
            {
                Concepto o;
                if (borr.Contains(c.Id)) continue;
                if (!cs.TryGetValue(c.Id, out o) || !Gana(o.Mod, Clave(o), c.Mod, Clave(c))) cs[c.Id] = c;
            }
            Dictionary<int, Abono> ab = new Dictionary<int, Abono>();
            foreach (Abono x in a.Abonos.Concat(b.Abonos))
            {
                Abono o;
                if (borr.Contains(x.Id) || borr.Contains(x.ConceptoId)) continue;
                if (!ab.TryGetValue(x.Id, out o) || !Gana(o.Mod, Clave(o), x.Mod, Clave(x))) ab[x.Id] = x;
            }
            r.Conceptos = cs.Values.OrderBy(x => x.Alta).ThenBy(x => x.Id).ToList();
            r.Abonos = ab.Values.OrderBy(x => x.Alta).ThenBy(x => x.Id).ToList();
            r.Borrados = borr.OrderBy(x => x).ToList();
            bool ga = a.IngresoMod != b.IngresoMod ? a.IngresoMod > b.IngresoMod
                : a.IngresoQ15 != b.IngresoQ15 ? a.IngresoQ15 > b.IngresoQ15 : a.IngresoQ30 >= b.IngresoQ30;
            Datos g = ga ? a : b;
            r.IngresoQ15 = g.IngresoQ15; r.IngresoQ30 = g.IngresoQ30; r.IngresoMod = g.IngresoMod;
            return r;
        }
    }

    // ------------------------------------------------------------------ Sincronización por GitHub
    // El token (fine-grained, permiso Contents de lectura y escritura) da acceso a un repositorio PRIVADO
    // del usuario, Control_Gastos_Datos, donde vive datos.json. Dos apps con acceso al mismo repositorio
    // quedan unidas. Cada subida exige el sha anterior: si otro equipo escribió antes, se vuelve a mezclar.
    enum SyncEstado { Desconectado, Sincronizando, AlDia, SinConexion, Error }

    class SyncException : Exception { public SyncException(string m) : base(m) { } }

    static class Sync
    {
        public const string Repo = "Control_Gastos_Datos";
        public static string Api = "https://api.github.com";
        public static string Token, Login, Mensaje = "";
        public static SyncEstado Estado = SyncEstado.Desconectado;
        public static DateTime Ultima;
        public static bool Lento;                      // ventana minimizada: se consulta con menos frecuencia
        public static Action Cambio;                   // refrescar el indicador
        public static Func<Datos, Datos> Aplicar;      // mezcla en el hilo de la ventana; null = ocupada, reintentar

        static readonly object candado = new object();
        static readonly AutoResetEvent aviso = new AutoResetEvent(false);
        static string etag, sha, canonRemoto;
        static volatile bool fin;

        static string RutaToken
        {
            get
            {
                string dir = Store.Prueba ? Path.GetDirectoryName(Store.Ruta)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ControlGastos");
                return Path.Combine(dir, "token.dat");
            }
        }

        public static void CargarToken()
        {
            try
            {
                if (File.Exists(RutaToken))
                    Token = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(RutaToken), null, DataProtectionScope.CurrentUser));
            }
            catch { Token = null; }
        }

        // El token se guarda cifrado con la cuenta de Windows y fuera de Documentos (que puede ir a OneDrive)
        static void GuardarToken()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RutaToken));
            File.WriteAllBytes(RutaToken, ProtectedData.Protect(Encoding.UTF8.GetBytes(Token), null, DataProtectionScope.CurrentUser));
        }

        public static void Desconectar()
        {
            lock (candado)
            {
                Token = null; Login = null; etag = null; sha = null; canonRemoto = null;
                try { File.Delete(RutaToken); } catch { }
            }
            Poner(SyncEstado.Desconectado, "");
        }

        // Comprueba el token contra GitHub y, si sirve, lo guarda. Lanza SyncException con el motivo si no.
        public static void Conectar(string token)
        {
            lock (candado)
            {
                string antes = Token, loginAntes = Login;
                try
                {
                    Token = token; Login = null; etag = null; sha = null; canonRemoto = null;
                    Identificar();
                    GuardarToken();
                }
                catch { Token = antes; Login = loginAntes; throw; }
            }
            Avisar();
        }

        public static void Iniciar()
        {
            Thread t = new Thread(Bucle);
            t.IsBackground = true;
            t.Start();
        }

        public static void Avisar() { aviso.Set(); }

        static void Bucle()
        {
            while (!fin)
            {
                int espera = Lento ? 60000 : 5000;
                if (Token != null)
                {
                    try { lock (candado) { if (Token != null && !fin) Ciclo(Aplicar); } }
                    catch (SyncException ex) { Poner(SyncEstado.Error, ex.Message); espera = 60000; }
                    catch (WebException) { Poner(SyncEstado.SinConexion, "Sin conexión: los cambios se enviarán al volver internet."); espera = 15000; }
                    catch (Exception ex) { if (!fin) Poner(SyncEstado.Error, ex.Message); espera = 30000; }
                }
                aviso.WaitOne(espera);
            }
        }

        // Al cerrar la app: si quedó algo sin enviar, se envía antes de terminar
        public static void Terminar()
        {
            fin = true; aviso.Set();
            if (Token == null || Estado == SyncEstado.Desconectado || Estado == SyncEstado.Error) return;
            if (canonRemoto != null && Mezcla.Canon(Store.D) == canonRemoto) return;
            if (!Monitor.TryEnter(candado, 8000)) return;
            try { Ciclo(delegate(Datos r) { return Store.Mezclar(r) ? Store.D : null; }); }
            catch { }
            finally { Monitor.Exit(candado); }
        }

        static void Poner(SyncEstado e, string m)
        {
            Estado = e; Mensaje = m;
            Action c = Cambio;
            if (c != null) try { c(); } catch { }
        }

        static void Identificar()
        {
            string cuerpo; int s = Pedir("GET", "/user", null, null, out cuerpo);
            if (s != 200) throw Fallo(s, "comprobar el token");
            string login = Obj(cuerpo)["login"] as string;
            s = Pedir("GET", "/repos/" + login + "/" + Repo, null, null, out cuerpo);
            if (s == 404) throw new SyncException("No se encontró el repositorio " + login + "/" + Repo + ", o el token no tiene acceso a él.");
            if (s != 200) throw Fallo(s, "abrir el repositorio de datos");
            object priv;
            if (!Obj(cuerpo).TryGetValue("private", out priv) || !(priv is bool) || !(bool)priv)
                throw new SyncException("El repositorio " + Repo + " es público y cualquiera vería tus gastos. Cámbialo a privado en GitHub para poder sincronizar.");
            Login = login;
        }

        static void Ciclo(Func<Datos, Datos> aplicar)
        {
            if (Login == null) { Poner(SyncEstado.Sincronizando, "Conectando…"); Identificar(); }
            string ruta = "/repos/" + Login + "/" + Repo + "/contents/datos.json";
            for (int intento = 0; intento < 5; intento++)
            {
                string cuerpo, tag = etag;
                int s = Pedir("GET", ruta, null, tag, out cuerpo);
                Datos remoto = null;
                if (s == 200)
                {
                    Dictionary<string, object> o = Obj(cuerpo);
                    sha = (string)o["sha"];
                    remoto = Store.DeTexto(Encoding.UTF8.GetString(Convert.FromBase64String((string)o["content"])));
                    if (remoto.Version > Datos.Formato) throw new SyncException("Los datos los guardó una versión más nueva de la app. Actualiza esta para seguir sincronizando.");
                    canonRemoto = Mezcla.Canon(remoto);
                }
                else if (s == 404) { sha = null; canonRemoto = null; remoto = new Datos(); }
                else if (s == 304) remoto = new Datos();   // sin novedades: mezclar con vacío deja lo local
                else throw Fallo(s, "leer los datos");

                Datos mezcla = aplicar(remoto);
                if (mezcla == null) { etag = null; return; }   // hay un diálogo abierto: se aplica en el siguiente ciclo
                string canon = Mezcla.Canon(mezcla);
                if (canon == canonRemoto) { Ultima = DateTime.Now; Poner(SyncEstado.AlDia, ""); return; }

                Poner(SyncEstado.Sincronizando, "Enviando cambios…");
                Dictionary<string, object> envio = new Dictionary<string, object>();
                envio["message"] = "Actualizar datos (PC)";
                envio["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Store.ATexto(mezcla)));
                if (sha != null) envio["sha"] = sha;
                etag = null;
                s = Pedir("PUT", ruta, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(envio), null, out cuerpo);
                if (s == 200 || s == 201)
                {
                    sha = (string)((Dictionary<string, object>)Obj(cuerpo)["content"])["sha"];
                    canonRemoto = canon;
                    Ultima = DateTime.Now; Poner(SyncEstado.AlDia, "");
                    return;
                }
                if (s != 409 && s != 422) throw Fallo(s, "guardar los datos");
                Thread.Sleep(300 * (intento + 1));   // otro equipo guardó antes: leer y mezclar otra vez
            }
            Avisar();
        }

        static SyncException Fallo(int s, string que)
        {
            if (s == 401) return new SyncException("GitHub no acepta el token: está mal copiado, venció o fue eliminado.");
            if (s == 403 || s == 404) return new SyncException("El token no tiene permiso para " + que + ". Necesita acceso a " + Repo + " con Contents en \"Read and write\".");
            if (s == 429) return new SyncException("GitHub pidió esperar un momento. Se reintenta solo.");
            return new SyncException("GitHub respondió " + s + " al " + que + ". Se reintenta solo.");
        }

        static Dictionary<string, object> Obj(string json)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json);
        }

        static int Pedir(string metodo, string ruta, string cuerpo, string siCambia, out string respuesta)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(Api + ruta);
            r.Method = metodo; r.UserAgent = "ControlGastos"; r.Accept = "application/vnd.github+json";
            r.Timeout = 15000; r.ReadWriteTimeout = 15000; r.AllowAutoRedirect = false;
            if (r.Proxy != null) r.Proxy.Credentials = CredentialCache.DefaultCredentials;
            r.Headers["Authorization"] = "Bearer " + Token;
            r.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            if (siCambia != null) r.Headers["If-None-Match"] = siCambia;
            if (cuerpo != null)
            {
                byte[] b = Encoding.UTF8.GetBytes(cuerpo);
                r.ContentType = "application/json"; r.ContentLength = b.Length;
                using (Stream st = r.GetRequestStream()) st.Write(b, 0, b.Length);
            }
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)r.GetResponse(); }
            catch (WebException ex)
            {
                resp = ex.Response as HttpWebResponse;
                if (resp == null) throw;
            }
            using (resp)
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                respuesta = sr.ReadToEnd();
                int s = (int)resp.StatusCode;
                if (metodo == "GET" && s == 200 && ruta.EndsWith("/datos.json")) etag = resp.Headers["ETag"];
                return s;
            }
        }
    }

    // ------------------------------------------------------------------ Diálogo: sincronizar

    class SyncForm : Form
    {
        TextBox token; Btn conectar; Label estado; System.Windows.Forms.Timer reloj;

        public SyncForm()
        {
            UI.PrepararDialogo(this, "Sincronizar con el celular");
            bool unido = Sync.Token != null;
            int W = UI.S(540), pad = UI.S(20), y = UI.S(16), cw = W - 2 * pad;
            Label t = UI.Lbl(unido ? "Este equipo está conectado" : "Unir este equipo con tu celular", UI.H2, UI.Ink);
            t.SetBounds(pad - 2, y, cw, UI.S(28)); Controls.Add(t); y += UI.S(36);
            Btn cerrar = new Btn("Cerrar", BK.Secondary, 100); cerrar.DialogResult = DialogResult.Cancel;

            if (unido)
            {
                Label d = UI.Lbl("Todas las apps que tengan el mismo token ven los mismos datos. Para unir el celular, copia el token y pégalo en la app de Android, en Sincronizar.", UI.Base, UI.Ink);
                d.TextAlign = ContentAlignment.TopLeft; d.SetBounds(pad, y, cw, UI.S(60)); Controls.Add(d); y += UI.S(66);
                estado = UI.Lbl("", UI.Base, UI.Muted); estado.TextAlign = ContentAlignment.TopLeft;
                estado.SetBounds(pad, y, cw, UI.S(64)); Controls.Add(estado); y += UI.S(72);
                Btn copiar = new Btn("Copiar token", BK.Primary, 130); copiar.Location = new Point(pad, y);
                copiar.Click += delegate
                {
                    try { Clipboard.SetText(Sync.Token); copiar.Text = "Copiado"; copiar.Invalidate(); }
                    catch (Exception ex) { MessageBox.Show(this, "No se pudo copiar: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                Btn quitar = new Btn("Desconectar", BK.Danger, 120); quitar.Location = new Point(copiar.Right + UI.S(8), y);
                quitar.Click += delegate
                {
                    if (MessageBox.Show(this, "¿Dejar de sincronizar este equipo?\n\nTus datos se quedan aquí, pero los cambios ya no pasarán al celular ni al revés.",
                        "Desconectar", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    // en otro hilo: el ciclo en curso puede estar esperando a esta ventana
                    Thread h = new Thread(Sync.Desconectar); h.Start();
                    DialogResult = DialogResult.OK;
                };
                Controls.Add(copiar); Controls.Add(quitar);
                Mostrar();
                reloj = new System.Windows.Forms.Timer(); reloj.Interval = 1000; reloj.Tick += delegate { Mostrar(); }; reloj.Start();
            }
            else
            {
                Paso("1.  Crea en GitHub el repositorio privado " + Sync.Repo + ".", "Crear repositorio",
                    "https://github.com/new?name=" + Sync.Repo + "&visibility=private", pad, cw, ref y);
                Paso("2.  Crea un token con acceso solo a ese repositorio y permiso Contents: Read and write.", "Crear token",
                    "https://github.com/settings/personal-access-tokens/new?name=Control+de+gastos&contents=write", pad, cw, ref y);
                Label l = UI.Lbl("3.  Pega aquí el token. Usa el mismo en el celular.", UI.Base, UI.Ink); l.SetBounds(pad, y, cw, UI.S(22)); Controls.Add(l); y += UI.S(26);
                token = new TextBox(); token.Font = UI.Base; token.UseSystemPasswordChar = true; token.MaxLength = 255;
                token.SetBounds(pad, y, cw, UI.S(26)); Controls.Add(token); y += UI.S(36);
                estado = UI.Lbl("Trata el token como una contraseña: quien lo tenga puede ver tus gastos.", UI.Small, UI.Muted);
                estado.TextAlign = ContentAlignment.TopLeft; estado.SetBounds(pad, y, cw, UI.S(54)); Controls.Add(estado); y += UI.S(60);
                conectar = new Btn("Conectar", BK.Primary, 120);
                conectar.Location = new Point(W - pad - cerrar.Width - UI.S(8) - conectar.Width, y);
                conectar.Click += delegate { Conectar(); };
                Controls.Add(conectar); AcceptButton = conectar; ActiveControl = token;
            }
            cerrar.Location = new Point(W - pad - cerrar.Width, y); Controls.Add(cerrar); CancelButton = cerrar;
            ClientSize = new Size(W, y + cerrar.Height + UI.S(18));
        }

        protected override void Dispose(bool d) { if (d && reloj != null) reloj.Dispose(); base.Dispose(d); }

        void Paso(string texto, string boton, string url, int x, int w, ref int y)
        {
            Btn b = new Btn(boton, BK.Secondary, 150); b.Location = new Point(x + w - b.Width, y);
            b.Click += delegate { try { Process.Start(url); } catch { } };
            Label l = UI.Lbl(texto, UI.Base, UI.Ink); l.SetBounds(x, y - UI.S(3), w - b.Width - UI.S(12), UI.S(40));
            Controls.Add(l); Controls.Add(b); y += UI.S(50);
        }

        void Mostrar()
        {
            string s = Sync.Login != null ? "Repositorio: " + Sync.Login + "/" + Sync.Repo + "\n" : "";
            if (Sync.Ultima != default(DateTime)) s += "Última sincronización: " + Sync.Ultima.ToString("dd/MM/yyyy HH:mm:ss") + "\n";
            estado.Text = s + Sync.Mensaje;
            estado.ForeColor = Sync.Estado == SyncEstado.Error ? UI.Red : UI.Muted;
        }

        void Conectar()
        {
            string v = token.Text.Trim();
            if (v == "" || v.Any(ch => ch <= ' ' || ch > '~')) { estado.ForeColor = UI.Red; estado.Text = "Pega el token completo, sin espacios."; return; }
            conectar.Enabled = false; estado.ForeColor = UI.Muted; estado.Text = "Comprobando con GitHub…";
            Thread t = new Thread(delegate()
            {
                string err = null;
                try { Sync.Conectar(v); }
                catch (SyncException ex) { err = ex.Message; }
                catch (WebException) { err = "No se pudo llegar a GitHub. Revisa tu conexión a internet."; }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (err == null) { DialogResult = DialogResult.OK; return; }
                        estado.ForeColor = UI.Red; estado.Text = err; conectar.Enabled = true;
                    });
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true; t.Start();
        }
    }

    // ------------------------------------------------------------------ Copia instalada (ver Instalador.cs)

    static class Instalada
    {
        const string Clave = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ControlGastos";
        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ControlGastos"); } }
        static bool Es { get { return string.Equals(Path.GetDirectoryName(Application.ExecutablePath), Dir, StringComparison.OrdinalIgnoreCase); } }

        // La actualización automática solo cambia el .exe: aquí se pone al día el número en "Aplicaciones instaladas"
        public static void AnotarVersion()
        {
            try
            {
                if (!Es) return;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Clave, true))
                    if (k != null) k.SetValue("DisplayVersion", Updater.VersionLocal.ToString());
            }
            catch { }
        }

        public static void Desinstalar(bool silencioso)
        {
            const string t = "Desinstalar Control de gastos";
            if (!Es)
            {
                if (!silencioso) MessageBox.Show("Esta copia no se instaló con el instalador. Para quitarla basta con borrar el archivo.", t, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!silencioso && MessageBox.Show("¿Desinstalar Control de gastos?\n\nTus datos no se borran: quedan en Documentos\\ControlGastos.", t,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            int yo = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName("ControlGastos"))
                try
                {
                    if (p.Id == yo || !string.Equals(p.MainModule.FileName, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) continue;
                    p.CloseMainWindow();
                    if (!p.WaitForExit(10000)) { if (!silencioso) MessageBox.Show("Cierra Control de gastos y vuelve a intentarlo.", t); return; }
                }
                catch { }
            foreach (Environment.SpecialFolder f in new Environment.SpecialFolder[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
                try { File.Delete(Path.Combine(Environment.GetFolderPath(f), "Control de gastos.lnk")); } catch { }
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"ControlGastos\token.dat")); } catch { }
            try { Registry.CurrentUser.DeleteSubKey(Clave, false); } catch { }
            // el .exe no puede borrarse a sí mismo: lo hace cmd cuando este proceso termina
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /q \"" + Application.ExecutablePath + "*\" & rmdir \"" + Dir + "\"");
            psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.WorkingDirectory = Path.GetTempPath();
            Process.Start(psi);
            if (!silencioso) MessageBox.Show("Control de gastos se desinstaló.", t, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
