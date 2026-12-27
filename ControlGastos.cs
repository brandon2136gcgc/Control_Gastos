using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Control de gastos")]
[assembly: AssemblyProduct("Control de gastos")]
[assembly: AssemblyFileVersion("9.0")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace ControlGastos
{
    // ------------------------------------------------------------------ Datos

    public class Concepto
    {
        public int Id;
        public string Nombre;
        public bool EsDeuda;      // true = deuda con saldo; false = gasto fijo mensual
        public long Inicial;      // valor total de la deuda
        public long Q15;          // cuota de la quincena del 15
        public long Q30;          // cuota de la quincena del 30
        public string Vence;      // yyyy-MM-dd si es una deuda de pago único; vacío si va por cuotas
        public string Creada;     // yyyy-MM-dd
        public string Nota;
        public long Alta;         // cuándo se creó y se modificó, en ms desde 1970 (para ordenar y sincronizar)
        public long Mod;
    }

    public class Abono
    {
        public int Id;
        public int ConceptoId;
        public string Fecha;      // yyyy-MM-dd, o vacío si no se conoce
        public long Valor;
        public string Tipo;       // Pago total / Cuota quincena 15 / Cuota quincena 30 / Otro valor
        public string Nota;
        public long Alta;
        public long Mod;
    }

    public class Datos
    {
        public const int Formato = 2;
        public int Version = Formato;
        public long IngresoQ15;
        public long IngresoQ30;
        public long IngresoMod;
        public List<int> Borrados = new List<int>();   // Ids eliminados, para que otro equipo no los devuelva
        public List<Concepto> Conceptos = new List<Concepto>();
        public List<Abono> Abonos = new List<Abono>();
    }

    // Cómo va el pago de una quincena: 0 todavía no toca, 1 toca pagar (rojo), 2 pagada (verde)
    public class EstadoPago
    {
        public int Estado; public DateTime Vence; public List<Abono> Pagos = new List<Abono>();
    }

    // Una línea de "Total mes": lo que hay que pagar de un concepto en una quincena de este mes
    public class PagoMes
    {
        public Concepto C; public long Valor; public int Estado;   // Estado: como en EstadoPago
    }

    static class Store
    {
        public static string Ruta;
        public static bool Prueba;      // datos indicados con /datos
        public static Datos D = new Datos();

        public static bool Cargar()
        {
            if (Ruta == null)
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ControlGastos");
                Directory.CreateDirectory(dir);
                Ruta = Path.Combine(dir, "datos.json");
            }
            if (!File.Exists(Ruta)) { D = new Datos(); return true; }
            try
            {
                D = Leer(Ruta);
            }
            catch (Exception ex)
            {
                string bak = Ruta + ".bak";
                bool ok = false;
                if (File.Exists(bak))
                {
                    try { D = Leer(bak); ok = true; } catch { }
                }
                if (!ok)
                {
                    MessageBox.Show("No se pudo leer el archivo de datos:\n" + Ruta + "\n\n" + ex.Message +
                        "\n\nLa aplicación se cierra sin tocar nada para no perder información. " +
                        "En la carpeta 'respaldos' hay copias de días anteriores.",
                        "Control de gastos", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
                MessageBox.Show("El archivo de datos estaba dañado y se recuperó la copia anterior (datos.json.bak).",
                    "Control de gastos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            RespaldoDiario();
            if (Migrar(D)) return Guardar();
            return true;
        }

        static Datos Leer(string ruta)
        {
            return DeTexto(File.ReadAllText(ruta, Encoding.UTF8));
        }

        static readonly DateTime Epoca = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public static long Ahora() { return (long)(DateTime.UtcNow - Epoca).TotalMilliseconds; }

        public static string ATexto(Datos d) { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(d); }

        // Hasta la V2 los Id eran 1, 2, 3...: dos equipos distintos repetirían los mismos. Se cambian por Ids al azar.
        const int IdMinimo = 1000000;
        static bool Migrar(Datos d)
        {
            d.Version = Datos.Formato;
            if (d.Conceptos.All(c => c.Id >= IdMinimo) && d.Abonos.All(a => a.Id >= IdMinimo)) return false;
            Dictionary<int, int> nuevos = new Dictionary<int, int>();
            long n = 1;
            foreach (Concepto c in d.Conceptos)
                if (c.Id < IdMinimo) { int id = NuevoId(); nuevos[c.Id] = id; c.Id = id; c.Alta = n++; c.Mod = Ahora(); }
            foreach (Abono a in d.Abonos)
            {
                int id;
                if (nuevos.TryGetValue(a.ConceptoId, out id)) a.ConceptoId = id;
                if (a.Id < IdMinimo) { a.Id = NuevoId(); a.Alta = n++; a.Mod = Ahora(); }
            }
            if (d.IngresoMod == 0 && d.IngresoQ15 + d.IngresoQ30 > 0) d.IngresoMod = Ahora();
            return true;
        }

        // Une lo que llegó de otro equipo con lo de aquí. Falso si no se pudo guardar.
        public static bool Mezclar(Datos remoto)
        {
            Datos antes = D, m = Mezcla.Unir(D, remoto);
            if (Mezcla.Canon(m) == Mezcla.Canon(antes)) return true;
            D = m;
            if (Guardar()) return true;
            D = antes;
            return false;
        }

        public static void Borrar(Concepto c)
        {
            foreach (Abono a in D.Abonos.Where(x => x.ConceptoId == c.Id).ToList()) Borrar(a);
            D.Conceptos.Remove(c); D.Borrados.Add(c.Id);
        }

        public static void Borrar(Abono a) { D.Abonos.Remove(a); D.Borrados.Add(a.Id); }

        public static Datos DeTexto(string json)
        {
            Datos d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Datos>(json);
            if (d == null) throw new InvalidDataException("El archivo está vacío.");
            if (d.Conceptos == null) d.Conceptos = new List<Concepto>();
            if (d.Abonos == null) d.Abonos = new List<Abono>();
            if (d.Borrados == null) d.Borrados = new List<int>();
            return d;
        }

        static void RespaldoDiario()
        {
            try
            {
                string dir = Path.Combine(Path.GetDirectoryName(Ruta), "respaldos");
                Directory.CreateDirectory(dir);
                string hoy = Path.Combine(dir, "datos-" + DateTime.Now.ToString("yyyy-MM-dd") + ".json");
                if (!File.Exists(hoy)) File.Copy(Ruta, hoy);
                string[] todos = Directory.GetFiles(dir, "datos-*.json");
                Array.Sort(todos, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < todos.Length - 30; i++) File.Delete(todos[i]);
            }
            catch { }
        }

        public static bool Guardar()
        {
            try
            {
                string json = ATexto(D);
                string tmp = Ruta + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(Ruta)) File.Copy(Ruta, Ruta + ".bak", true);
                File.Copy(tmp, Ruta, true);
                File.Delete(tmp);
                Sync.Avisar();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("No se pudieron guardar los cambios:\n" + ex.Message + "\n\nArchivo: " + Ruta,
                    "Control de gastos", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        static readonly Random azar = new Random(Guid.NewGuid().GetHashCode());
        public static int NuevoId()
        {
            while (true)
            {
                int id = azar.Next(IdMinimo, int.MaxValue);
                if (D.Conceptos.All(c => c.Id != id) && D.Abonos.All(a => a.Id != id) && !D.Borrados.Contains(id)) return id;
            }
        }

        public static List<Abono> AbonosDe(Concepto c)
        {
            return D.Abonos.Where(a => a.ConceptoId == c.Id)
                .OrderByDescending(a => a.Fecha ?? "").ThenByDescending(a => a.Alta).ToList();
        }

        public static long Abonado(Concepto c)
        {
            long t = 0;
            foreach (Abono a in D.Abonos) if (a.ConceptoId == c.Id) t += a.Valor;
            return t;
        }

        public static long Saldo(Concepto c) { return Math.Max(0, c.Inicial - Abonado(c)); }

        public static bool EsUnico(Concepto c) { return c.EsDeuda && !string.IsNullOrEmpty(c.Vence); }

        public static DateTime FechaVence(Concepto c)
        {
            return DateTime.ParseExact(c.Vence, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // Lo que toca pagar este mes en cada quincena. Un pago único cuenta por su saldo solo en el mes
        // en que vence; si ya venció, cuenta en la quincena actual hasta que se pague.
        public static void PagoDelMes(Concepto c, DateTime hoy, out long q15, out long q30)
        {
            q15 = c.Q15; q30 = c.Q30;
            if (!EsUnico(c)) return;
            q15 = 0; q30 = 0;
            DateTime v = FechaVence(c);
            if (v < hoy.Date) v = hoy.Date;
            if (v.Year != hoy.Year || v.Month != hoy.Month) return;
            if (v.Day <= 15) q15 = Saldo(c); else q30 = Saldo(c);
        }

        // A qué quincena pertenece: 1 = la del 15, 2 = la del 30, 3 = a las dos, 0 = sin cuota definida.
        // Un pago único va en la de su fecha; si ya venció, en la actual hasta que se pague.
        public static int Quincenas(Concepto c, DateTime hoy)
        {
            if (!EsUnico(c)) return (c.Q15 > 0 ? 1 : 0) | (c.Q30 > 0 ? 2 : 0);
            DateTime v = FechaVence(c);
            if (v < hoy.Date && !Pagada(c)) v = hoy.Date;
            return v.Day <= 15 ? 1 : 2;
        }

        // Día de pago de la quincena en el mes de esa fecha: el 15, o el 30 (en febrero, el último día).
        // Si cae en fin de semana o festivo, se paga el día hábil anterior.
        public static DateTime DiaPago(int q, DateTime mes)
        {
            DateTime d = new DateTime(mes.Year, mes.Month, q == 1 ? 15 : Math.Min(30, DateTime.DaysInMonth(mes.Year, mes.Month)));
            while (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday || Festivo(d)) d = d.AddDays(-1);
            return d;
        }

        static readonly int[] FestivosFijos = { 101, 501, 720, 807, 1208, 1225 };                 // mes y día
        static readonly int[] FestivosLunes = { 106, 319, 629, 709, 815, 1012, 1101, 1111 };      // pasan al lunes siguiente (709: Ley 2578 de 2026)
        static readonly int[] FestivosPascua = { -3, -2, 43, 64, 71 };                            // días desde el domingo de Pascua

        // Festivos de Colombia, calculados para cualquier año. El APK usa los mismos (dias.txt lo comprueba).
        public static bool Festivo(DateTime d)
        {
            if (FestivosFijos.Contains(d.Month * 100 + d.Day)) return true;
            if (d.DayOfWeek == DayOfWeek.Monday)
                for (int i = 0; i < 7; i++) { DateTime x = d.AddDays(-i); if (FestivosLunes.Contains(x.Month * 100 + x.Day)) return true; }
            return FestivosPascua.Contains((d.Date - Pascua(d.Year)).Days);
        }

        static DateTime Pascua(int y)
        {
            int a = y % 19, b = y / 100, c = y % 100, h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
            int l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7, m = (a + 11 * h + 22 * l) / 451, n = h + l - 7 * m + 114;
            return new DateTime(y, n / 31, n % 31 + 1);
        }

        // Al llegar el día de pago sin registrarlo queda en rojo, aunque cambie el mes, hasta que se registre uno.
        // Pagada queda en verde hasta que termine el mes. Un pago hecho antes del día cubre la del mes anterior
        // si quedó debiendo; si no, es un pago adelantado. No cuentan los días anteriores a la creación del concepto.
        // El APK hace lo mismo en Datos.kt (estados.txt lo comprueba).
        public static EstadoPago Pago(Concepto c, int q, DateTime hoy)
        {
            EstadoPago r = new EstadoPago(); hoy = hoy.Date;
            if (EsUnico(c))
            {
                r.Vence = FechaVence(c);
                r.Estado = Pagada(c) ? 2 : hoy >= r.Vence ? 1 : 0;
                return r;
            }
            if (q != 1 && q != 2) return r;
            string creada = c.Creada ?? "";
            Dictionary<DateTime, List<Abono>> pagos = new Dictionary<DateTime, List<Abono>>();
            foreach (Abono a in D.Abonos.Where(z => z.ConceptoId == c.Id && z.Fecha != null && z.Fecha.Length == 10 && (QuincenaAbono(z, c, hoy) & q) != 0)
                .OrderBy(z => z.Fecha, StringComparer.Ordinal).ThenBy(z => z.Alta).ThenBy(z => z.Id))
            {
                DateTime f = DateTime.ParseExact(a.Fecha, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                DateTime dia = DiaPago(q, f), previo = DiaPago(q, f.AddMonths(-1));
                if (f < dia && Cuenta(previo, creada) && !pagos.ContainsKey(previo)) dia = previo;
                if (!pagos.ContainsKey(dia)) pagos[dia] = new List<Abono>();
                pagos[dia].Add(a);
            }
            DateTime este = DiaPago(q, hoy), ant = DiaPago(q, hoy.AddMonths(-1));
            r.Vence = este;
            if (pagos.ContainsKey(este)) { r.Estado = 2; r.Pagos = pagos[este]; return r; }
            if (hoy >= este) { r.Estado = Cuenta(este, creada) ? 1 : 0; return r; }
            if (pagos.ContainsKey(ant))
            {
                if (!pagos[ant].Any(z => z.Fecha.Substring(0, 7) == hoy.ToString("yyyy-MM", CultureInfo.InvariantCulture))) return r;
                r.Estado = 2; r.Vence = ant; r.Pagos = pagos[ant];
            }
            else if (Cuenta(ant, creada)) { r.Estado = 1; r.Vence = ant; }
            return r;
        }

        // Lo que hay que pagar este mes en esa quincena, deudas y gastos fijos. Suma lo mismo que las tarjetas de arriba.
        public static List<PagoMes> TotalMes(int q, DateTime hoy)
        {
            List<PagoMes> r = new List<PagoMes>();
            foreach (Concepto c in Vigentes())
            {
                long a, b; PagoDelMes(c, hoy, out a, out b);
                PagoMes p = new PagoMes(); p.C = c; p.Valor = q == 1 ? a : b;
                if (p.Valor <= 0) continue;
                EstadoPago e = Pago(c, q, hoy);
                p.Estado = EsUnico(c) || e.Vence == DiaPago(q, hoy) ? e.Estado : 0;   // no cuenta un pago atrasado del mes anterior
                r.Add(p);
            }
            return r;
        }

        static bool Cuenta(DateTime dia, string creada)
        {
            return string.CompareOrdinal(dia.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), creada) >= 0;
        }

        // Un abono va en la quincena de su cuota; si no la dice, en la de su deuda; si esa no tiene una sola, en la de su fecha.
        public static int QuincenaAbono(Abono a, Concepto c, DateTime hoy)
        {
            if (a.Tipo == "Cuota quincena 15") return 1;
            if (a.Tipo == "Cuota quincena 30") return 2;
            int q = c == null ? 0 : Quincenas(c, hoy);
            if (q == 1 || q == 2 || a.Fecha == null || a.Fecha.Length != 10) return q;
            return int.Parse(a.Fecha.Substring(8)) <= 15 ? 1 : 2;
        }

        public static string TextoVence(DateTime v)
        {
            int d = (v.Date - DateTime.Today).Days;
            if (d == 0) return "vence hoy";
            if (d == 1) return "vence mañana";
            if (d > 1) return "faltan " + d + " días";
            return d == -1 ? "venció ayer" : "venció hace " + (-d) + " días";
        }

        public static bool Pagada(Concepto c) { return c.EsDeuda && Saldo(c) <= 0; }

        public static IEnumerable<Concepto> DeudasActivas() { return D.Conceptos.Where(c => c.EsDeuda && !Pagada(c)); }
        public static IEnumerable<Concepto> DeudasPagadas() { return D.Conceptos.Where(c => Pagada(c)); }
        public static IEnumerable<Concepto> Fijos() { return D.Conceptos.Where(c => !c.EsDeuda); }
        public static IEnumerable<Concepto> Vigentes() { return D.Conceptos.Where(c => !Pagada(c)); }

        public static string FechaPago(Concepto c)
        {
            string m = "";
            foreach (Abono a in D.Abonos)
                if (a.ConceptoId == c.Id && !string.IsNullOrEmpty(a.Fecha) && string.CompareOrdinal(a.Fecha, m) > 0) m = a.Fecha;
            return m;
        }

        public static string PrimerAbono(Concepto c)
        {
            string m = "";
            foreach (Abono a in D.Abonos)
                if (a.ConceptoId == c.Id && !string.IsNullOrEmpty(a.Fecha) && (m == "" || string.CompareOrdinal(a.Fecha, m) < 0)) m = a.Fecha;
            return m;
        }
    }

    // ------------------------------------------------------------------ Utilidades de interfaz

    static class UI
    {
        public static float K = 1f;
        public static int S(int v) { return (int)Math.Round(v * K); }

        public static readonly Color Bg = Color.FromArgb(242, 244, 248);
        public static readonly Color Card = Color.White;
        public static readonly Color Ink = Color.FromArgb(28, 36, 48);
        public static readonly Color Muted = Color.FromArgb(104, 115, 132);
        public static readonly Color Border = Color.FromArgb(222, 227, 235);
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentDark = Color.FromArgb(29, 78, 196);
        public static readonly Color AccentSoft = Color.FromArgb(234, 241, 255);
        public static readonly Color Green = Color.FromArgb(22, 150, 72);
        public static readonly Color Red = Color.FromArgb(214, 48, 49);
        public static readonly Color Header = Color.FromArgb(24, 33, 52);

        public static readonly Font Base = new Font("Segoe UI", 9.75f);
        public static readonly Font Bold = new Font("Segoe UI", 9.75f, FontStyle.Bold);
        public static readonly Font Small = new Font("Segoe UI", 8.5f);
        public static readonly Font SmallBold = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        public static readonly Font H1 = new Font("Segoe UI", 16f, FontStyle.Bold);
        public static readonly Font H2 = new Font("Segoe UI", 12f, FontStyle.Bold);
        public static readonly Font Big = new Font("Segoe UI", 15f, FontStyle.Bold);

        static readonly NumberFormatInfo Nfi = CrearNfi();
        static NumberFormatInfo CrearNfi()
        {
            NumberFormatInfo n = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
            n.NumberGroupSeparator = ".";
            n.NumberDecimalSeparator = ",";
            return n;
        }
        public static readonly CultureInfo Es = new CultureInfo("es-CO");

        public static string Miles(long v) { return v.ToString("N0", Nfi); }
        public static string Money(long v) { return (v < 0 ? "-$ " : "$ ") + Math.Abs(v).ToString("N0", Nfi); }

        public static string Fecha(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return "Sin fecha";
            DateTime d;
            if (DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return d.ToString("dd/MM/yyyy");
            return iso;
        }

        public static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d < 2) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, Rectangle r, int rad)
        {
            using (GraphicsPath p = Round(r, rad))
            using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, Color c, float w, Rectangle r, int rad)
        {
            using (GraphicsPath p = Round(r, rad))
            using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        public static Label Lbl(string t, Font f, Color c)
        {
            Label l = new Label();
            l.Text = t; l.Font = f; l.ForeColor = c; l.AutoSize = false;
            l.BackColor = Color.Transparent; l.TextAlign = ContentAlignment.MiddleLeft;
            l.UseMnemonic = false;
            return l;
        }

        public static void PrepararDialogo(Form f, string titulo)
        {
            f.Text = titulo;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false; f.MinimizeBox = false;
            f.StartPosition = FormStartPosition.CenterParent;
            f.ShowInTaskbar = false;
            f.BackColor = Bg; f.Font = Base; f.ForeColor = Ink;
            f.AutoScaleMode = AutoScaleMode.None;
        }

        public static Bitmap DibujarIcono(int n)
        {
            Bitmap b = new Bitmap(n, n, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);
                Rectangle r = new Rectangle(0, 0, n - 1, n - 1);
                using (GraphicsPath p = Round(r, Math.Max(2, n / 5)))
                using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(59, 130, 246), Color.FromArgb(22, 150, 72), 45f))
                    g.FillPath(br, p);
                using (Font f = new Font("Segoe UI", n * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("$", f, Brushes.White, new RectangleF(0, n * 0.02f, n, n), sf);
                }
            }
            return b;
        }

        public static void GuardarIcono(string ruta)
        {
            int[] tam = new int[] { 16, 24, 32, 48, 256 };
            List<byte[]> pngs = new List<byte[]>();
            foreach (int t in tam)
                using (Bitmap b = DibujarIcono(t))
                using (MemoryStream ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
            using (FileStream fs = File.Create(ruta))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)tam.Length);
                int off = 6 + 16 * tam.Length;
                for (int i = 0; i < tam.Length; i++)
                {
                    w.Write((byte)(tam[i] >= 256 ? 0 : tam[i])); w.Write((byte)(tam[i] >= 256 ? 0 : tam[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(off);
                    off += pngs[i].Length;
                }
                foreach (byte[] p in pngs) w.Write(p);
            }
        }
    }

    enum BK { Primary, Secondary, Danger, Dark, Check }

    class Btn : Button
    {
        public BK Kind;
        public Color Under = Color.Empty;
        bool hover, down;

        public Btn(string text, BK kind, int width)
        {
            Text = text; Kind = kind; Font = UI.Bold;
            Size = new Size(UI.S(width), UI.S(34));
            Cursor = Cursors.Hand; FlatStyle = FlatStyle.Flat; UseMnemonic = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Under != Color.Empty ? Under : (Parent != null ? Parent.BackColor : UI.Bg));
            Color fill, fore, border;
            switch (Kind)
            {
                case BK.Primary:
                    fill = down ? Color.FromArgb(23, 64, 168) : hover ? UI.AccentDark : UI.Accent; fore = Color.White; border = fill; break;
                case BK.Check:
                    fill = down ? Color.FromArgb(14, 110, 52) : hover ? Color.FromArgb(18, 130, 62) : UI.Green; fore = Color.White; border = fill; break;
                case BK.Danger:
                    fill = down ? Color.FromArgb(250, 215, 215) : hover ? Color.FromArgb(253, 232, 232) : Color.White; fore = UI.Red; border = Color.FromArgb(240, 180, 180); break;
                case BK.Dark:
                    fill = down ? Color.FromArgb(62, 76, 104) : hover ? Color.FromArgb(50, 63, 90) : Color.FromArgb(38, 50, 74); fore = Color.White; border = Color.FromArgb(70, 84, 112); break;
                default:
                    fill = down ? Color.FromArgb(226, 231, 240) : hover ? Color.FromArgb(240, 243, 248) : Color.White; fore = UI.Ink; border = Color.FromArgb(205, 212, 223); break;
            }
            if (!Enabled) { fill = Color.FromArgb(232, 235, 240); fore = Color.FromArgb(160, 168, 180); border = fill; }
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            UI.FillRound(g, fill, r, UI.S(7));
            UI.StrokeRound(g, border, 1f, r, UI.S(7));
            if (Focused && ShowFocusCues)
                UI.StrokeRound(g, Kind == BK.Primary ? Color.White : UI.Accent, 1f, Rectangle.Inflate(r, -3, -3), UI.S(5));
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    class TabBtn : Control
    {
        public bool Sel;
        bool hover;
        public TabBtn()
        {
            Cursor = Cursors.Hand; Font = UI.Bold;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(UI.Bg);
            TextRenderer.DrawText(g, Text, Sel ? UI.Bold : UI.Base, ClientRectangle, Sel ? UI.Accent : hover ? UI.Ink : UI.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (Sel)
                using (SolidBrush b = new SolidBrush(UI.Accent)) g.FillRectangle(b, 0, Height - UI.S(3), Width, UI.S(3));
        }
    }

    class MoneyBox : TextBox
    {
        bool busy;
        public MoneyBox() { TextAlign = HorizontalAlignment.Right; MaxLength = 18; }

        public long Value
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                foreach (char ch in Text) if (ch >= '0' && ch <= '9') sb.Append(ch);
                if (sb.Length == 0) return 0;
                if (sb.Length > 13) sb.Length = 13;
                return long.Parse(sb.ToString());
            }
            set { Text = value <= 0 ? "" : UI.Miles(value); }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
            base.OnKeyPress(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            if (!busy)
            {
                busy = true;
                int desdeFin = Text.Length - SelectionStart;
                long v = Value;
                string f = v == 0 ? "" : UI.Miles(v);
                if (f != Text)
                {
                    Text = f;
                    SelectionStart = Math.Max(0, f.Length - desdeFin);
                }
                busy = false;
            }
            base.OnTextChanged(e);
        }
    }

    class OptionCard : Control
    {
        public string Titulo = "", Sub = "", Tipo = "";
        public long Valor = -1;          // -1 = sin valor fijo
        public bool Marcado;
        public Control Hijo;             // caja de texto opcional a la derecha

        public OptionCard()
        {
            Cursor = Cursors.Hand; Height = UI.S(56); TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Hijo != null) Hijo.Location = new Point(Width - UI.S(14) - Hijo.Width, (Height - Hijo.Height) / 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : UI.Bg);
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill = !Enabled ? Color.FromArgb(236, 239, 244) : Marcado ? UI.AccentSoft : UI.Card;
            UI.FillRound(g, fill, r, UI.S(8));
            UI.StrokeRound(g, Marcado ? UI.Accent : (Focused ? Color.FromArgb(150, 170, 210) : UI.Border), Marcado ? 2f : 1f, r, UI.S(8));
            if (Hijo != null && Hijo.BackColor != fill && !(Hijo is TextBox)) Hijo.BackColor = fill;

            int d = UI.S(18), cx = UI.S(14), cy = (Height - d) / 2;
            using (Pen p = new Pen(Marcado ? UI.Accent : Color.FromArgb(170, 178, 192), 2f))
                g.DrawEllipse(p, cx, cy, d, d);
            if (Marcado)
                using (SolidBrush b = new SolidBrush(UI.Accent))
                    g.FillEllipse(b, cx + UI.S(5), cy + UI.S(5), d - UI.S(10), d - UI.S(10));

            int tx = UI.S(44);
            int derecha = UI.S(14);
            string val = Valor >= 0 && Hijo == null ? UI.Money(Valor) : null;
            int wv = 0;
            if (val != null) wv = TextRenderer.MeasureText(g, val, UI.H2).Width + UI.S(8);
            if (Hijo != null) wv = Hijo.Width + UI.S(10);
            int tw = Width - tx - derecha - wv;
            Color ink = Enabled ? UI.Ink : UI.Muted;
            bool conSub = !string.IsNullOrEmpty(Sub);
            TextFormatFlags fl = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            if (conSub)
            {
                TextRenderer.DrawText(g, Titulo, UI.Bold, new Rectangle(tx, UI.S(8), tw, UI.S(20)), ink, fl);
                TextRenderer.DrawText(g, Sub, UI.Small, new Rectangle(tx, UI.S(28), tw, UI.S(20)), UI.Muted, fl);
            }
            else TextRenderer.DrawText(g, Titulo, UI.Bold, new Rectangle(tx, 0, tw, Height), ink, fl);
            if (val != null)
                TextRenderer.DrawText(g, val, UI.H2, new Rectangle(Width - derecha - wv, 0, wv, Height), Enabled ? UI.Ink : UI.Muted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    class BufPanel : FlowLayoutPanel
    {
        public BufPanel() { DoubleBuffered = true; }
    }

    // ------------------------------------------------------------------ Resumen superior

    // Pestaña "Total mes": una tarjeta por quincena con deudas, gastos fijos y el total a pagar.
    class TotalPanel : Control
    {
        int quincena;
        List<PagoMes>[] datos = { new List<PagoMes>(), new List<PagoMes>() };

        public TotalPanel()
        {
            DoubleBuffered = true; ResizeRedraw = true; BackColor = UI.Bg; Dock = DockStyle.Top;
        }

        public void Mostrar(int q)
        {
            quincena = q;
            for (int i = 0; i < 2; i++) datos[i] = Store.TotalMes(i + 1, DateTime.Now);
            Height = AltoTarjeta() + UI.S(12) + (q == 0 ? UI.S(80) : 0) + UI.S(8);
            Invalidate();
        }

        static int AltoLista(List<PagoMes> l)
        {
            int grupos = (l.Any(p => p.C.EsDeuda) ? 1 : 0) + (l.Any(p => !p.C.EsDeuda) ? 1 : 0);
            return grupos == 0 ? UI.S(34) : grupos * UI.S(34) + l.Count * UI.S(24);
        }

        int AltoTarjeta()
        {
            int a = 0;
            for (int i = 0; i < 2; i++) if (quincena == 0 || quincena == i + 1) a = Math.Max(a, AltoLista(datos[i]));
            return UI.S(48) + a + UI.S(84);
        }

        const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
        const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;

        static void Linea(Graphics g, Rectangle r, string a, Font fa, Color ca, string b, Font fb, Color cb)
        {
            int w = TextRenderer.MeasureText(b, fb).Width + UI.S(6);
            TextRenderer.DrawText(g, a, fa, new Rectangle(r.X, r.Y, Math.Max(0, r.Width - w), r.Height), ca, L);
            TextRenderer.DrawText(g, b, fb, r, cb, R);
        }

        static void Pie(Graphics g, Rectangle r, string titulo, List<PagoMes> l)
        {
            long total = l.Sum(p => p.Valor), pagado = l.Where(p => p.Estado == 2).Sum(p => p.Valor);
            Linea(g, new Rectangle(r.X, r.Y, r.Width, UI.S(32)), titulo, UI.Bold, UI.Ink, UI.Money(total), UI.H1, UI.Accent);
            Rectangle b = new Rectangle(r.X, r.Y + UI.S(34), r.Width, UI.S(22));
            if (total > 0 && pagado == total) Linea(g, b, "✓ Todo pagado", UI.Bold, UI.Green, "", UI.Base, UI.Ink);
            else Linea(g, b, "Ya pagado: " + UI.Money(pagado), UI.Base, pagado > 0 ? UI.Green : UI.Muted, "Falta: " + UI.Money(total - pagado), UI.Bold, l.Any(p => p.Estado == 1) ? UI.Red : UI.Ink);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UI.Bg);
            int m = UI.S(16), gap = UI.S(12), pad = UI.S(16), alto = AltoTarjeta(), n = quincena == 0 ? 2 : 1;
            int w = (Width - 2 * m - (n - 1) * gap) / n, x = m;
            for (int i = 0; i < 2; i++)
            {
                if (quincena != 0 && quincena != i + 1) continue;
                Rectangle r = new Rectangle(x, UI.S(4), w, alto);
                UI.FillRound(g, UI.Card, r, UI.S(10)); UI.StrokeRound(g, UI.Border, 1f, r, UI.S(10));
                int ix = x + pad, iw = w - 2 * pad, y = r.Y + UI.S(10);
                Linea(g, new Rectangle(ix, y, iw, UI.S(28)), "Quincena " + (i == 0 ? "15" : "30"), UI.H2, UI.Ink, "se paga el " + Store.DiaPago(i + 1, DateTime.Now).ToString("dddd dd'/'MM", UI.Es), UI.Base, UI.Muted);
                y += UI.S(34);
                if (datos[i].Count == 0) TextRenderer.DrawText(g, "No hay nada para pagar en esta quincena.", UI.Base, new Rectangle(ix, y, iw, UI.S(28)), UI.Muted, L);
                foreach (bool deuda in new bool[] { true, false })
                {
                    List<PagoMes> l = datos[i].Where(p => p.C.EsDeuda == deuda).ToList();
                    if (l.Count == 0) continue;
                    Linea(g, new Rectangle(ix, y + UI.S(6), iw, UI.S(26)), deuda ? "DEUDAS" : "GASTOS FIJOS", UI.SmallBold, UI.Accent, UI.Money(l.Sum(p => p.Valor)), UI.SmallBold, UI.Accent);
                    y += UI.S(34);
                    foreach (PagoMes p in l)
                    {
                        Color c = p.Estado == 2 ? UI.Green : p.Estado == 1 ? UI.Red : UI.Ink;
                        Linea(g, new Rectangle(ix, y, iw, UI.S(24)), (p.Estado == 2 ? "✓ " : "") + p.C.Nombre, UI.Base, c, UI.Money(p.Valor), UI.Base, c);
                        y += UI.S(24);
                    }
                }
                using (Pen p = new Pen(UI.Border)) g.DrawLine(p, ix, r.Bottom - UI.S(78), ix + iw, r.Bottom - UI.S(78));
                Pie(g, new Rectangle(ix, r.Bottom - UI.S(70), iw, UI.S(60)), "TOTAL A PAGAR", datos[i]);
                x += w + gap;
            }
            if (quincena != 0) return;
            Rectangle t = new Rectangle(m, UI.S(4) + alto + gap, Width - 2 * m, UI.S(72));
            UI.FillRound(g, UI.AccentSoft, t, UI.S(10)); UI.StrokeRound(g, UI.Accent, 1f, t, UI.S(10));
            Pie(g, new Rectangle(t.X + pad, t.Y + UI.S(8), t.Width - 2 * pad, UI.S(60)), "TOTAL A PAGAR EN EL MES", datos[0].Concat(datos[1]).ToList());
        }
    }

    class SummaryPanel : Control
    {
        public int Sel;                 // quincena filtrada: 0 todas, 1 la del 15, 2 la del 30
        public Action<int> Elegir;

        // Las dos quincenas y el total del mes se pueden tocar para filtrar las listas.
        int Tarjeta(int x)
        {
            int pad = UI.S(16), gap = UI.S(12), w = (Width - 2 * pad - 3 * gap) / 4;
            for (int i = 0; i < 3; i++)
                if (x >= pad + i * (w + gap) && x < pad + i * (w + gap) + w) return i;
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) { Cursor = Tarjeta(e.X) >= 0 ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = Tarjeta(e.X);
            if (i < 0 || Elegir == null) return;
            Elegir(i == 2 || Sel == i + 1 ? 0 : i + 1);
        }

        public SummaryPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = UI.S(112);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UI.Bg);
            long q15 = 0, q30 = 0, saldo = 0, abonado = 0; int nDeu = 0, nVig = 0;
            foreach (Concepto c in Store.Vigentes())
            {
                long a, b; Store.PagoDelMes(c, DateTime.Now, out a, out b);
                q15 += a; q30 += b; nVig++;
            }
            foreach (Concepto c in Store.DeudasActivas()) { saldo += Store.Saldo(c); abonado += Store.Abonado(c); nDeu++; }
            long i15 = Store.D.IngresoQ15, i30 = Store.D.IngresoQ30;
            bool primera = DateTime.Now.Day <= 15;

            int pad = UI.S(16), gap = UI.S(12), top = UI.S(14);
            int w = (Width - 2 * pad - 3 * gap) / 4, h = Height - top - UI.S(4);
            for (int i = 0; i < 4; i++)
            {
                Rectangle r = new Rectangle(pad + i * (w + gap), top, w, h);
                bool actual = (i == 0 && primera) || (i == 1 && !primera);
                bool marcada = Sel == 0 ? actual : i == Sel - 1;
                UI.FillRound(g, Sel != 0 && marcada ? Color.FromArgb(234, 241, 255) : UI.Card, r, UI.S(10));
                UI.StrokeRound(g, marcada ? UI.Accent : UI.Border, marcada ? 2f : 1f, r, UI.S(10));
                string titulo, valor, linea; Color cl = UI.Muted;
                if (i == 0 || i == 1)
                {
                    long pagar = i == 0 ? q15 : q30, ing = i == 0 ? i15 : i30;
                    titulo = (i == 0 ? "QUINCENA 15" : "QUINCENA 30") + (actual ? "  ·  ACTUAL" : "");
                    valor = UI.Money(pagar);
                    if (ing > 0)
                    {
                        long queda = ing - pagar;
                        linea = (queda >= 0 ? "Te queda " : "Te falta ") + UI.Money(Math.Abs(queda)) + " de " + UI.Money(ing);
                        cl = queda >= 0 ? UI.Green : UI.Red;
                    }
                    else linea = "Ingreso sin definir";
                }
                else if (i == 2)
                {
                    titulo = "TOTAL DEL MES"; valor = UI.Money(q15 + q30);
                    if (i15 + i30 > 0)
                    {
                        long queda = i15 + i30 - q15 - q30;
                        linea = (queda >= 0 ? "Te queda " : "Te falta ") + UI.Money(Math.Abs(queda)) + " en el mes";
                        cl = queda >= 0 ? UI.Green : UI.Red;
                    }
                    else linea = nVig + (nVig == 1 ? " concepto activo" : " conceptos activos");
                }
                else
                {
                    titulo = "DEUDA PENDIENTE"; valor = UI.Money(saldo);
                    linea = nDeu == 0 ? "Sin deudas activas" : nDeu + (nDeu == 1 ? " deuda" : " deudas") + "  ·  abonado " + UI.Money(abonado);
                }
                int x = r.X + UI.S(14), tw = r.Width - UI.S(24);
                TextFormatFlags fl = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
                TextRenderer.DrawText(g, titulo, UI.SmallBold, new Rectangle(x, r.Y + UI.S(8), tw, UI.S(18)), actual ? UI.Accent : UI.Muted, fl);
                TextRenderer.DrawText(g, valor, UI.Big, new Rectangle(x - UI.S(2), r.Y + UI.S(27), tw, UI.S(34)), UI.Ink, fl);
                TextRenderer.DrawText(g, linea, UI.Small, new Rectangle(x, r.Y + UI.S(64), tw, UI.S(20)), cl, fl);
            }
        }
    }

    // ------------------------------------------------------------------ Tarjeta de deuda / gasto fijo

    class DebtCard : Control
    {
        public Concepto C;
        public int Quincena;            // sección en la que está
        Btn bAbonar, bVer, bEditar, bCheck;
        EstadoPago pago;

        public DebtCard(Concepto c, int q, MainForm owner)
        {
            C = c; Quincena = q; pago = Store.Pago(c, q, DateTime.Now);
            BackColor = pago.Estado == 1 ? Color.FromArgb(254, 240, 240) : pago.Estado == 2 ? Color.FromArgb(235, 250, 240) : UI.Card;
            Margin = new Padding(0, 0, 0, UI.S(10));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = UI.S(c.EsDeuda ? 114 : 74);
            if (c.EsDeuda)
            {
                bAbonar = new Btn("Abonar", BK.Primary, 100);
                bAbonar.Click += delegate { owner.Abonar(C, Quincena); };
                bVer = new Btn("Ver abonos", BK.Secondary, 100);
                bVer.Click += delegate { owner.VerAbonos(C); };
                Controls.Add(bAbonar); Controls.Add(bVer);
            }
            else if (q != 0)
            {
                bCheck = new Btn(pago.Estado == 2 ? "✓  Pagado" : "☐  Ya pagué", pago.Estado == 2 ? BK.Check : BK.Secondary, 120);
                bCheck.Click += delegate { owner.MarcarPago(C, Quincena); };
                Controls.Add(bCheck);
            }
            bEditar = new Btn("Editar", BK.Secondary, 80);
            bEditar.Click += delegate { owner.Editar(C); };
            Controls.Add(bEditar);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (bEditar == null) return;   // el constructor fija el alto antes de crear los botones
            int pad = UI.S(16), gap = UI.S(8);
            if (C.EsDeuda)
            {
                int y = Height - UI.S(14) - bEditar.Height;
                bEditar.Location = new Point(Width - pad - bEditar.Width, y);
                bVer.Location = new Point(bEditar.Left - gap - bVer.Width, y);
                bAbonar.Location = new Point(bVer.Left - gap - bAbonar.Width, y);
            }
            else
            {
                bEditar.Location = new Point(Width - pad - bEditar.Width, (Height - bEditar.Height) / 2);
                if (bCheck != null) bCheck.Location = new Point(bEditar.Left - gap - bCheck.Width, bEditar.Top);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UI.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color tono = pago.Estado == 1 ? UI.Red : UI.Green;
            if (pago.Estado != 0) r.Inflate(-1, -1);
            UI.FillRound(g, BackColor, r, UI.S(10));
            UI.StrokeRound(g, pago.Estado == 0 ? UI.Border : tono, pago.Estado == 0 ? 1f : 2f, r, UI.S(10));
            int pad = UI.S(16);
            string aviso = pago.Estado == 0 ? "" : pago.Estado == 2 ? (C.EsDeuda ? "✓ Pagada" : "✓ Pagado") + " · quincena del " + pago.Vence.ToString("dd/MM")
                : pago.Vence == DateTime.Today ? "Toca pagar hoy" : "Pendiente desde el " + pago.Vence.ToString("dd/MM/yyyy");
            int avisoW = aviso == "" ? 0 : TextRenderer.MeasureText(aviso, UI.SmallBold).Width + UI.S(6);
            TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;

            if (C.EsDeuda)
            {
                int rightW = UI.S(320);
                int lw = Math.Max(UI.S(120), Width - rightW - 2 * pad);
                long ab = Store.Abonado(C), saldo = Store.Saldo(C), mes = C.Q15 + C.Q30;
                TextRenderer.DrawText(g, C.Nombre, UI.H2, new Rectangle(pad - UI.S(2), UI.S(10), lw - avisoW, UI.S(28)), UI.Ink, L);
                TextRenderer.DrawText(g, aviso, UI.SmallBold, new Rectangle(pad, UI.S(10), lw, UI.S(28)), tono, R);
                Rectangle bar = new Rectangle(pad, UI.S(46), lw, UI.S(8));
                UI.FillRound(g, Color.FromArgb(230, 234, 241), bar, UI.S(4));
                double p = C.Inicial > 0 ? Math.Min(1.0, (double)ab / C.Inicial) : 0;
                if (p > 0)
                    UI.FillRound(g, UI.Green, new Rectangle(bar.X, bar.Y, Math.Max(bar.Height, (int)(bar.Width * p)), bar.Height), UI.S(4));
                TextRenderer.DrawText(g, "Abonado " + UI.Money(ab) + " de " + UI.Money(C.Inicial) + "  ·  " + Math.Floor(p * 100) + " %",
                    UI.Base, new Rectangle(pad, UI.S(60), lw, UI.S(22)), UI.Ink, L);
                string cuota; Color colCuota = UI.Muted;
                if (Store.EsUnico(C))
                {
                    DateTime v = Store.FechaVence(C);
                    cuota = "Pago único el " + v.ToString("dd/MM/yyyy") + "  ·  " + Store.TextoVence(v);
                    int dias = (v - DateTime.Today).Days;
                    if (dias < 0) colCuota = UI.Red; else if (dias <= 7) colCuota = Color.FromArgb(180, 95, 6);
                }
                else if (mes == 0) cuota = "Sin cuota definida";
                else
                {
                    List<string> partes = new List<string>();
                    if (C.Q15 > 0) partes.Add("quincena 15: " + UI.Money(C.Q15));
                    if (C.Q30 > 0) partes.Add("quincena 30: " + UI.Money(C.Q30));
                    long meses = (saldo + mes - 1) / mes;
                    cuota = "Cuota " + string.Join("  ·  ", partes.ToArray()) + "  ·  " + (meses == 1 ? "falta 1 mes" : "faltan " + meses + " meses");
                }
                TextRenderer.DrawText(g, cuota, colCuota == UI.Muted ? UI.Small : UI.SmallBold, new Rectangle(pad, UI.S(84), lw, UI.S(20)), colCuota, L);
                TextRenderer.DrawText(g, "Saldo pendiente", UI.Small, new Rectangle(Width - pad - rightW, UI.S(8), rightW, UI.S(18)), UI.Muted, R);
                TextRenderer.DrawText(g, UI.Money(saldo), UI.Big, new Rectangle(Width - pad - rightW, UI.S(25), rightW + UI.S(3), UI.S(34)), UI.Ink, R);
            }
            else
            {
                int btnW = bEditar.Width + UI.S(20) + (bCheck == null ? 0 : bCheck.Width + UI.S(8));
                int valW = UI.S(190);
                int lw = Math.Max(UI.S(120), Width - 2 * pad - btnW - valW);
                TextRenderer.DrawText(g, C.Nombre, UI.H2, new Rectangle(pad - UI.S(2), UI.S(11), lw - avisoW, UI.S(28)), UI.Ink, L);
                TextRenderer.DrawText(g, aviso, UI.SmallBold, new Rectangle(pad, UI.S(11), lw, UI.S(28)), tono, R);
                TextRenderer.DrawText(g, "Quincena 15: " + UI.Money(C.Q15) + "   ·   Quincena 30: " + UI.Money(C.Q30),
                    UI.Small, new Rectangle(pad, UI.S(40), lw, UI.S(20)), UI.Muted, L);
                int vx = Width - pad - btnW - valW;
                TextRenderer.DrawText(g, "Total al mes", UI.Small, new Rectangle(vx, UI.S(11), valW, UI.S(18)), UI.Muted, R);
                TextRenderer.DrawText(g, UI.Money(C.Q15 + C.Q30), UI.H2, new Rectangle(vx, UI.S(30), valW + UI.S(2), UI.S(28)), UI.Ink, R);
            }
        }
    }

    // ------------------------------------------------------------------ Diálogo: registrar abono

    class AbonoForm : Form
    {
        Concepto c; long saldo;
        List<OptionCard> ops = new List<OptionCard>();
        OptionCard opOtro; MoneyBox otro; DateTimePicker fecha; TextBox nota; Label prev; Btn guardar;
        public Abono Resultado;

        public AbonoForm(Concepto con)
        {
            c = con; saldo = Store.Saldo(c);
            UI.PrepararDialogo(this, "Registrar abono");
            int W = UI.S(500), pad = UI.S(20), y = UI.S(16), cw = W - 2 * pad;

            Label n = UI.Lbl(c.Nombre, UI.H2, UI.Ink); n.SetBounds(pad - 2, y, cw, UI.S(28)); Controls.Add(n); y += UI.S(28);
            Label s = UI.Lbl("Saldo pendiente: " + UI.Money(saldo) + (Store.EsUnico(c) ? "  ·  fecha de pago: " + UI.Fecha(c.Vence) : ""), UI.Base, UI.Muted); s.SetBounds(pad, y, cw, UI.S(22)); Controls.Add(s); y += UI.S(34);
            Label q = UI.Lbl("¿Cuánto vas a abonar?", UI.Bold, UI.Ink); q.SetBounds(pad, y, cw, UI.S(22)); Controls.Add(q); y += UI.S(28);

            OptionCard cTotal = Agregar("Pago total", "Pagas todo lo que debes y la deuda pasa al histórico", saldo, "Pago total", true, pad, cw, ref y);
            OptionCard c15 = null, c30 = null;
            if (c.Q15 > 0) c15 = Agregar("Cuota fija · quincena 15", SubCuota(c.Q15), Math.Min(c.Q15, saldo), "Cuota quincena 15", true, pad, cw, ref y);
            if (c.Q30 > 0) c30 = Agregar("Cuota fija · quincena 30", SubCuota(c.Q30), Math.Min(c.Q30, saldo), "Cuota quincena 30", true, pad, cw, ref y);
            if (c.Q15 == 0 && c.Q30 == 0 && !Store.EsUnico(c))
                Agregar("Cuota fija", "Esta deuda no tiene cuota definida; puedes ponerla con Editar", -1, "", false, pad, cw, ref y);

            opOtro = Agregar("Otro valor", "Escribe cuánto vas a pagar", -1, "Otro valor", true, pad, cw, ref y);
            otro = new MoneyBox(); otro.Font = UI.H2; otro.Width = UI.S(150);
            opOtro.Hijo = otro; opOtro.Controls.Add(otro);
            otro.Location = new Point(opOtro.Width - UI.S(14) - otro.Width, (opOtro.Height - otro.Height) / 2);
            otro.Enter += delegate { Marcar(opOtro); };
            otro.TextChanged += delegate { Actualizar(); };

            y += UI.S(8);
            int wf = UI.S(150);
            Label lf = UI.Lbl("Fecha del pago", UI.Small, UI.Muted); lf.SetBounds(pad, y, wf, UI.S(18)); Controls.Add(lf);
            Label ln = UI.Lbl("Nota (opcional)", UI.Small, UI.Muted); ln.SetBounds(pad + wf + UI.S(12), y, cw - wf - UI.S(12), UI.S(18)); Controls.Add(ln);
            y += UI.S(20);
            fecha = new DateTimePicker(); fecha.Format = DateTimePickerFormat.Custom; fecha.CustomFormat = "dd/MM/yyyy";
            fecha.Font = UI.Base; fecha.SetBounds(pad, y, wf, UI.S(26)); fecha.MaxDate = DateTime.Today.AddDays(1).AddSeconds(-1); Controls.Add(fecha);
            nota = new TextBox(); nota.Font = UI.Base; nota.MaxLength = 120; nota.SetBounds(pad + wf + UI.S(12), y, cw - wf - UI.S(12), UI.S(26)); Controls.Add(nota);
            y += UI.S(40);

            prev = UI.Lbl("", UI.Base, UI.Muted); prev.SetBounds(pad, y, cw, UI.S(22)); Controls.Add(prev); y += UI.S(34);

            Btn cancelar = new Btn("Cancelar", BK.Secondary, 100); cancelar.DialogResult = DialogResult.Cancel;
            guardar = new Btn("Guardar abono", BK.Primary, 140);
            cancelar.Location = new Point(W - pad - cancelar.Width, y);
            guardar.Location = new Point(cancelar.Left - UI.S(8) - guardar.Width, y);
            guardar.Click += Guardar;
            Controls.Add(guardar); Controls.Add(cancelar);
            y += guardar.Height + UI.S(18);
            ClientSize = new Size(W, y);
            AcceptButton = guardar; CancelButton = cancelar;

            bool primera = DateTime.Now.Day <= 15;
            OptionCard def = primera ? (c15 ?? c30) : (c30 ?? c15);
            if (Store.EsUnico(c)) def = cTotal;
            Marcar(def ?? opOtro);
            if (def == null) ActiveControl = otro; else ActiveControl = guardar;
        }

        // Si se abona desde la sección de una quincena, queda marcada la cuota de esa quincena.
        public void Preferir(int quincena)
        {
            string t = quincena == 1 ? "Cuota quincena 15" : quincena == 2 ? "Cuota quincena 30" : null;
            foreach (OptionCard o in ops) if (o.Tipo == t) { Marcar(o); ActiveControl = guardar; return; }
        }

        string SubCuota(long cuota)
        {
            return cuota > saldo ? "Tu cuota es " + UI.Money(cuota) + ", pero solo debes " + UI.Money(saldo) : "La cuota que tienes definida";
        }

        OptionCard Agregar(string titulo, string sub, long valor, string tipo, bool activo, int x, int w, ref int y)
        {
            OptionCard o = new OptionCard();
            o.Titulo = titulo; o.Sub = sub; o.Valor = valor; o.Tipo = tipo; o.Enabled = activo;
            o.SetBounds(x, y, w, UI.S(56));
            o.Click += delegate { Marcar(o); if (o == opOtro) otro.Focus(); };
            Controls.Add(o); ops.Add(o);
            y += UI.S(64);
            return o;
        }

        void Marcar(OptionCard o)
        {
            foreach (OptionCard x in ops) { x.Marcado = x == o; x.Invalidate(); }
            Actualizar();
        }

        long ValorElegido(out string tipo)
        {
            tipo = "";
            foreach (OptionCard x in ops)
                if (x.Marcado)
                {
                    tipo = x.Tipo;
                    return x == opOtro ? otro.Value : x.Valor;
                }
            return 0;
        }

        void Actualizar()
        {
            if (prev == null) return;
            string tipo; long v = ValorElegido(out tipo);
            if (v <= 0) { prev.Text = "Escribe el valor del abono."; prev.ForeColor = UI.Muted; guardar.Enabled = false; }
            else if (v > saldo) { prev.Text = "El valor supera lo que debes (" + UI.Money(saldo) + ")."; prev.ForeColor = UI.Red; guardar.Enabled = false; }
            else if (v == saldo) { prev.Text = "Con este abono la deuda queda pagada."; prev.ForeColor = UI.Green; guardar.Enabled = true; }
            else { prev.Text = "Saldo después del abono: " + UI.Money(saldo - v); prev.ForeColor = UI.Ink; guardar.Enabled = true; }
        }

        void Guardar(object sender, EventArgs e)
        {
            string tipo; long v = ValorElegido(out tipo);
            if (v <= 0 || v > saldo) return;
            if (tipo == "Otro valor" && v == saldo) tipo = "Pago total";
            Resultado = new Abono();
            Resultado.ConceptoId = c.Id; Resultado.Valor = v; Resultado.Tipo = tipo;
            Resultado.Fecha = fecha.Value.ToString("yyyy-MM-dd"); Resultado.Nota = nota.Text.Trim();
            DialogResult = DialogResult.OK;
        }
    }

    // ------------------------------------------------------------------ Diálogo: nueva deuda / editar

    class ConceptoForm : Form
    {
        public Concepto C; public bool Eliminar;
        bool nuevo, esDeuda, unico; long abonado;
        TextBox nombre, nota; MoneyBox total, q15, q30; OptionCard opDeuda, opUnico, opFijo; Label lblTotal, lblQ15, lblQ30, lblVence, info; DateTimePicker vence;

        public ConceptoForm(Concepto existente, bool esDeudaDefault)
        {
            nuevo = existente == null;
            C = existente;
            esDeuda = nuevo ? esDeudaDefault : existente.EsDeuda;
            unico = !nuevo && Store.EsUnico(existente);
            abonado = nuevo ? 0 : Store.Abonado(existente);
            UI.PrepararDialogo(this, nuevo ? "Añadir" : "Editar");
            int W = UI.S(640), pad = UI.S(20), y = UI.S(16), cw = W - 2 * pad, half = (cw - UI.S(12)) / 2;

            Label t = UI.Lbl(nuevo ? "Añadir nueva deuda o gasto" : "Editar " + (esDeuda ? "deuda" : "gasto fijo"), UI.H2, UI.Ink);
            t.SetBounds(pad - 2, y, cw, UI.S(28)); Controls.Add(t); y += UI.S(40);

            if (esDeuda || nuevo)   // una deuda existente puede pasar de cuotas a pago único y al revés
            {
                int n = nuevo ? 3 : 2, ow = (cw - (n - 1) * UI.S(12)) / n;
                opDeuda = CrearOpcion("Deuda a cuotas", "La pagas por quincena", pad, y, ow);
                opUnico = CrearOpcion("Pago único", "Todo en una fecha", pad + ow + UI.S(12), y, ow);
                opDeuda.Click += delegate { PonerTipo(true, false); };
                opUnico.Click += delegate { PonerTipo(true, true); };
                if (nuevo)
                {
                    opFijo = CrearOpcion("Gasto fijo", "Todos los meses", pad + 2 * (ow + UI.S(12)), y, ow);
                    opFijo.Click += delegate { PonerTipo(false, false); };
                }
                y += UI.S(70);
            }

            Label l1 = UI.Lbl("Nombre", UI.Small, UI.Muted); l1.SetBounds(pad, y, cw, UI.S(18)); Controls.Add(l1); y += UI.S(20);
            nombre = new TextBox(); nombre.Font = UI.Base; nombre.MaxLength = 60; nombre.SetBounds(pad, y, cw, UI.S(26)); Controls.Add(nombre); y += UI.S(40);

            lblTotal = UI.Lbl("", UI.Small, UI.Muted); lblTotal.SetBounds(pad, y, cw, UI.S(18)); Controls.Add(lblTotal); y += UI.S(20);
            total = new MoneyBox(); total.Font = UI.Base; total.SetBounds(pad, y, half, UI.S(26)); Controls.Add(total); y += UI.S(40);

            lblQ15 = UI.Lbl("Cuota quincena 15", UI.Small, UI.Muted); lblQ15.SetBounds(pad, y, half, UI.S(18)); Controls.Add(lblQ15);
            lblQ30 = UI.Lbl("Cuota quincena 30", UI.Small, UI.Muted); lblQ30.SetBounds(pad + half + UI.S(12), y, half, UI.S(18)); Controls.Add(lblQ30);
            lblVence = UI.Lbl("Fecha en que la pagas completa", UI.Small, UI.Muted); lblVence.SetBounds(pad, y, half, UI.S(18)); Controls.Add(lblVence);
            y += UI.S(20);
            q15 = new MoneyBox(); q15.Font = UI.Base; q15.SetBounds(pad, y, half, UI.S(26)); Controls.Add(q15);
            q30 = new MoneyBox(); q30.Font = UI.Base; q30.SetBounds(pad + half + UI.S(12), y, half, UI.S(26)); Controls.Add(q30);
            vence = new DateTimePicker(); vence.Format = DateTimePickerFormat.Custom; vence.CustomFormat = "dd/MM/yyyy"; vence.Font = UI.Base;
            vence.SetBounds(pad, y, half, UI.S(26)); vence.Value = DateTime.Today.AddMonths(1); Controls.Add(vence);
            y += UI.S(34);
            info = UI.Lbl("", UI.Small, UI.Muted); info.SetBounds(pad, y, cw, UI.S(20)); Controls.Add(info); y += UI.S(30);

            Label l5 = UI.Lbl("Nota (opcional)", UI.Small, UI.Muted); l5.SetBounds(pad, y, cw, UI.S(18)); Controls.Add(l5); y += UI.S(20);
            nota = new TextBox(); nota.Font = UI.Base; nota.MaxLength = 120; nota.SetBounds(pad, y, cw, UI.S(26)); Controls.Add(nota); y += UI.S(46);

            Btn cancelar = new Btn("Cancelar", BK.Secondary, 100); cancelar.DialogResult = DialogResult.Cancel;
            Btn guardar = new Btn(nuevo ? "Añadir" : "Guardar cambios", BK.Primary, nuevo ? 110 : 150);
            cancelar.Location = new Point(W - pad - cancelar.Width, y);
            guardar.Location = new Point(cancelar.Left - UI.S(8) - guardar.Width, y);
            guardar.Click += Guardar;
            Controls.Add(guardar); Controls.Add(cancelar);
            if (!nuevo)
            {
                Btn borrar = new Btn("Eliminar", BK.Danger, 100);
                borrar.Location = new Point(pad, y);
                borrar.Click += Borrar;
                Controls.Add(borrar);
            }
            y += guardar.Height + UI.S(18);
            ClientSize = new Size(W, y);
            AcceptButton = guardar; CancelButton = cancelar;

            if (!nuevo)
            {
                nombre.Text = C.Nombre; total.Value = C.Inicial; q15.Value = C.Q15; q30.Value = C.Q30; nota.Text = C.Nota ?? "";
                if (unico) vence.Value = Store.FechaVence(C);
            }
            total.TextChanged += delegate { Info(); };
            q15.TextChanged += delegate { Info(); };
            q30.TextChanged += delegate { Info(); };
            vence.ValueChanged += delegate { Info(); };
            PonerTipo(esDeuda, unico);
            ActiveControl = nombre;
        }

        OptionCard CrearOpcion(string titulo, string sub, int x, int y, int w)
        {
            OptionCard o = new OptionCard(); o.Titulo = titulo; o.Sub = sub;
            o.SetBounds(x, y, w, UI.S(56)); Controls.Add(o);
            return o;
        }

        public void PonerTipo(bool deuda, bool pagoUnico)
        {
            esDeuda = deuda; unico = deuda && pagoUnico;
            if (opDeuda != null) { opDeuda.Marcado = deuda && !unico; opDeuda.Invalidate(); }
            if (opUnico != null) { opUnico.Marcado = unico; opUnico.Invalidate(); }
            if (opFijo != null) { opFijo.Marcado = !deuda; opFijo.Invalidate(); }
            lblQ15.Visible = lblQ30.Visible = q15.Visible = q30.Visible = !unico;
            lblVence.Visible = vence.Visible = unico;
            total.Enabled = deuda;
            lblTotal.Text = !deuda ? "Valor total de la deuda (no aplica para gastos fijos)"
                : nuevo ? "Valor total de la deuda (lo que debes hoy)"
                : "Valor total de la deuda" + (abonado > 0 ? "  ·  ya abonado: " + UI.Money(abonado) : "");
            Info();
        }

        void Info()
        {
            if (info == null) return;
            if (unico)
            {
                DateTime v = vence.Value.Date;
                string t = Store.TextoVence(v);
                info.Text = char.ToUpper(t[0]) + t.Substring(1) + "   ·   se suma a la quincena " + (v.Day <= 15 ? "15" : "30") + " de " + v.ToString("MMMM 'de' yyyy", UI.Es);
                if (v < DateTime.Today) info.Text = char.ToUpper(t[0]) + t.Substring(1) + ": quedará marcada como vencida";
                return;
            }
            long mes = q15.Value + q30.Value;
            string s = "Total al mes: " + UI.Money(mes);
            if (esDeuda && mes > 0 && total.Value > abonado)
            {
                long meses = (total.Value - abonado + mes - 1) / mes;
                s += "   ·   terminarías de pagar en " + (meses == 1 ? "1 mes" : meses + " meses");
            }
            info.Text = s;
        }

        void Guardar(object sender, EventArgs e)
        {
            string n = nombre.Text.Trim();
            if (n == "") { Aviso("Escribe un nombre."); nombre.Focus(); return; }
            if (esDeuda && total.Value <= 0) { Aviso("Escribe el valor total de la deuda."); total.Focus(); return; }
            if (esDeuda && !nuevo && total.Value <= abonado && abonado > 0)
            {
                if (total.Value < abonado) { Aviso("El valor total no puede ser menor que lo ya abonado (" + UI.Money(abonado) + ")."); total.Focus(); return; }
            }
            if (!esDeuda && q15.Value + q30.Value <= 0) { Aviso("Escribe cuánto pagas en al menos una quincena."); q15.Focus(); return; }
            foreach (Concepto o in Store.Vigentes())
                if (o != C && string.Equals(o.Nombre, n, StringComparison.CurrentCultureIgnoreCase))
                { Aviso("Ya tienes un concepto activo llamado \"" + o.Nombre + "\"."); nombre.Focus(); return; }
            if (nuevo)
            {
                C = new Concepto();
                C.Creada = DateTime.Today.ToString("yyyy-MM-dd");
                C.EsDeuda = esDeuda;
            }
            // una cuota recién puesta empieza a contar desde hoy
            else if (!unico && (C.Q15 == 0 && q15.Value > 0 || C.Q30 == 0 && q30.Value > 0)) C.Creada = DateTime.Today.ToString("yyyy-MM-dd");
            C.Nombre = n; C.Inicial = esDeuda ? total.Value : 0; C.Nota = nota.Text.Trim();
            C.Q15 = unico ? 0 : q15.Value; C.Q30 = unico ? 0 : q30.Value;
            C.Vence = unico ? vence.Value.ToString("yyyy-MM-dd") : "";
            DialogResult = DialogResult.OK;
        }

        void Borrar(object sender, EventArgs e)
        {
            int n = Store.D.Abonos.Count(a => a.ConceptoId == C.Id);
            string msg = "¿Eliminar \"" + C.Nombre + "\"?";
            if (n > 0 && C.EsDeuda) msg += "\n\nTambién se borrarán sus " + n + (n == 1 ? " abono" : " abonos") + " (" + UI.Money(abonado) + ").";
            msg += "\n\nEsta acción no se puede deshacer.";
            if (MessageBox.Show(this, msg, "Eliminar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Eliminar = true;
            DialogResult = DialogResult.OK;
        }

        void Aviso(string s) { MessageBox.Show(this, s, "Falta un dato", MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }

    // ------------------------------------------------------------------ Diálogo: ingresos

    class IngresosForm : Form
    {
        MoneyBox a, b;
        public IngresosForm()
        {
            UI.PrepararDialogo(this, "Ingresos");
            int W = UI.S(420), pad = UI.S(20), y = UI.S(16), cw = W - 2 * pad, half = (cw - UI.S(12)) / 2;
            Label t = UI.Lbl("Lo que recibes cada quincena", UI.H2, UI.Ink); t.SetBounds(pad - 2, y, cw, UI.S(28)); Controls.Add(t); y += UI.S(32);
            Label s = UI.Lbl("Sirve para calcular cuánto te queda después de pagar.", UI.Small, UI.Muted); s.SetBounds(pad, y, cw, UI.S(20)); Controls.Add(s); y += UI.S(34);
            Label l1 = UI.Lbl("Quincena 15", UI.Small, UI.Muted); l1.SetBounds(pad, y, half, UI.S(18)); Controls.Add(l1);
            Label l2 = UI.Lbl("Quincena 30", UI.Small, UI.Muted); l2.SetBounds(pad + half + UI.S(12), y, half, UI.S(18)); Controls.Add(l2);
            y += UI.S(20);
            a = new MoneyBox(); a.Font = UI.Base; a.SetBounds(pad, y, half, UI.S(26)); a.Value = Store.D.IngresoQ15; Controls.Add(a);
            b = new MoneyBox(); b.Font = UI.Base; b.SetBounds(pad + half + UI.S(12), y, half, UI.S(26)); b.Value = Store.D.IngresoQ30; Controls.Add(b);
            y += UI.S(48);
            Btn cancelar = new Btn("Cancelar", BK.Secondary, 100); cancelar.DialogResult = DialogResult.Cancel;
            Btn guardar = new Btn("Guardar", BK.Primary, 110);
            cancelar.Location = new Point(W - pad - cancelar.Width, y);
            guardar.Location = new Point(cancelar.Left - UI.S(8) - guardar.Width, y);
            guardar.Click += delegate { Store.D.IngresoQ15 = a.Value; Store.D.IngresoQ30 = b.Value; DialogResult = DialogResult.OK; };
            Controls.Add(guardar); Controls.Add(cancelar);
            ClientSize = new Size(W, y + guardar.Height + UI.S(18));
            AcceptButton = guardar; CancelButton = cancelar;
        }
    }

    // ------------------------------------------------------------------ Ventana principal

    class Opcion
    {
        public int Id; public string Texto;
        public override string ToString() { return Texto; }
    }

    class MainForm : Form
    {
        SummaryPanel resumen;
        Panel header, tabBar, contenido;
        Label subtitulo;
        TabBtn[] tabs = new TabBtn[5];
        Panel[] paginas = new Panel[5];
        Btn btnNuevo;
        int tabActual;
        int quincena;                   // filtro: 0 todo el mes, 1 la del 15, 2 la del 30
        Btn[] btnQ = new Btn[3];

        BufPanel flowDeudas, flowFijos;
        TotalPanel totalMes;
        Label vacioDeudas, vacioFijos;
        ListView lvPagadas, lvDet, lvMovs;
        Label lblHist, lblDet, lblMovTotal;
        Btn btnBorrarHist, btnBorrarAbono;
        ComboBox filtro;
        bool cargando;

        public MainForm()
        {
            Text = "Control de gastos - V" + new Version(Application.ProductVersion).Major;
            AutoScaleMode = AutoScaleMode.None;
            Font = UI.Base; ForeColor = UI.Ink; BackColor = UI.Bg;
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(UI.S(1080), wa.Width), Math.Min(UI.S(740), wa.Height));
            MinimumSize = new Size(Math.Min(UI.S(900), wa.Width), Math.Min(UI.S(560), wa.Height));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            contenido = new Panel(); contenido.Dock = DockStyle.Fill; contenido.BackColor = UI.Bg;
            CrearPaginas();

            tabBar = new Panel(); tabBar.Dock = DockStyle.Top; tabBar.Height = UI.S(52); tabBar.BackColor = UI.Bg;
            for (int i = 0; i < 5; i++)
            {
                int k = i;
                tabs[i] = new TabBtn();
                tabs[i].Click += delegate { SelTab(k); };
                tabBar.Controls.Add(tabs[i]);
            }
            btnNuevo = new Btn("+ Añadir nueva deuda", BK.Primary, 190);
            btnNuevo.Click += delegate { Nuevo(tabActual != 1); };
            tabBar.Controls.Add(btnNuevo);
            tabBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(UI.Border)) e.Graphics.DrawLine(p, UI.S(16), tabBar.Height - 1, tabBar.Width - UI.S(16), tabBar.Height - 1);
            };
            tabBar.Resize += delegate { UbicarTabs(); };

            resumen = new SummaryPanel(); resumen.Dock = DockStyle.Top;
            resumen.Elegir = Filtrar;

            Panel barraQ = new Panel(); barraQ.Dock = DockStyle.Top; barraQ.Height = UI.S(48); barraQ.BackColor = UI.Bg;
            string[] nombresQ = { "Todo el mes", "Quincena 15", "Quincena 30" };
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                btnQ[i] = new Btn(nombresQ[i], i == 0 ? BK.Primary : BK.Secondary, 120);
                btnQ[i].Location = new Point(UI.S(16) + i * UI.S(128), UI.S(12));
                btnQ[i].Click += delegate { Filtrar(k); };
                barraQ.Controls.Add(btnQ[i]);
            }

            header = new Panel(); header.Dock = DockStyle.Top; header.Height = UI.S(68); header.BackColor = UI.Header;
            Label titulo = UI.Lbl("Control de gastos", UI.H1, Color.White); titulo.SetBounds(UI.S(14), UI.S(8), UI.S(420), UI.S(32)); header.Controls.Add(titulo);
            subtitulo = UI.Lbl("", UI.Base, Color.FromArgb(170, 184, 208)); subtitulo.SetBounds(UI.S(17), UI.S(39), UI.S(600), UI.S(22)); header.Controls.Add(subtitulo);
            Btn bIng = new Btn("Ingresos", BK.Dark, 100);
            bIng.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bIng.Location = new Point(header.Width - UI.S(16) - bIng.Width, (header.Height - bIng.Height) / 2);
            bIng.Click += delegate { Ingresos(); };
            header.Controls.Add(bIng);
            btnSync = new Btn("Sincronizar", BK.Dark, 160);
            btnSync.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSync.Location = new Point(bIng.Left - UI.S(10) - btnSync.Width, bIng.Top);
            btnSync.Click += delegate { using (SyncForm f = new SyncForm()) f.ShowDialog(this); PintarSync(); };
            header.Controls.Add(btnSync); btnSync.BringToFront();
            btnActualizar = new Btn("", BK.Primary, 230);
            btnActualizar.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnActualizar.Location = new Point(btnSync.Left - UI.S(10) - btnActualizar.Width, bIng.Top);
            btnActualizar.Visible = false;
            btnActualizar.Click += delegate
            {
                if (actualizada) Program.Reiniciar(this); else Process.Start(Updater.Repo);
            };
            header.Controls.Add(btnActualizar); btnActualizar.BringToFront();

            Controls.Add(contenido); Controls.Add(barraQ); Controls.Add(tabBar); Controls.Add(resumen); Controls.Add(header);

            Recargar();
            SelTab(0);
        }

        DateTime diaPintado;
        System.Windows.Forms.Timer relojDia;

        void PonerFecha()
        {
            DateTime hoy = DateTime.Now; diaPintado = hoy.Date;
            string mes = hoy.ToString("MMMM 'de' yyyy", UI.Es);
            mes = char.ToUpper(mes[0]) + mes.Substring(1);
            subtitulo.Text = mes + "   ·   " + (hoy.Day <= 15 ? "Quincena 15 (del 1 al 15)" : "Quincena 30 (del 16 al " + DateTime.DaysInMonth(hoy.Year, hoy.Month) + ")");
        }

        // ---- actualización: al abrir y cada hora mientras siga abierta

        Btn btnActualizar; bool actualizada; System.Windows.Forms.Timer relojAct;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Capturando) return;
            Sync.Cambio = delegate { try { BeginInvoke((MethodInvoker)PintarSync); } catch (InvalidOperationException) { } };
            Sync.Aplicar = AplicarRemoto;
            PintarSync();
            Sync.Iniciar();
            relojDia = new System.Windows.Forms.Timer(); relojDia.Interval = 60 * 1000;   // si cambia el día con la app abierta
            relojDia.Tick += delegate { if (DateTime.Today != diaPintado && IsWindowEnabled(Handle)) Recargar(); };
            relojDia.Start();
            if (!Updater.Activo) return;
            Updater.Buscar(AvisoVersion);
            relojAct = new System.Windows.Forms.Timer(); relojAct.Interval = 3600 * 1000;
            relojAct.Tick += delegate { Updater.Buscar(AvisoVersion); };
            relojAct.Start();
        }

        public bool Capturando;
        Btn btnSync;
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);

        // Llega del hilo de sincronización. Con un diálogo abierto (ventana deshabilitada) no se toca nada:
        // el diálogo está usando esos objetos; se aplica en la siguiente vuelta.
        Datos AplicarRemoto(Datos remoto)
        {
            Datos r = null;
            Invoke((MethodInvoker)delegate
            {
                if (!IsWindowEnabled(Handle)) return;
                Datos antes = Store.D;
                if (!Store.Mezclar(remoto)) return;
                if (Store.D != antes) Recargar();
                r = Store.DeTexto(Store.ATexto(Store.D));   // copia: el envío ocurre en otro hilo
            });
            return r;
        }

        void PintarSync()
        {
            string t = Sync.Token == null ? "Sincronizar"
                : Sync.Estado == SyncEstado.AlDia ? "Sincronizado"
                : Sync.Estado == SyncEstado.SinConexion ? "Sin conexión"
                : Sync.Estado == SyncEstado.Error ? "Revisar sincronía" : "Sincronizando…";
            if (btnSync.Text != t) { btnSync.Text = t; btnSync.Invalidate(); }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Sync.Lento = WindowState == FormWindowState.Minimized;
            if (!Sync.Lento) Sync.Avisar();
        }

        void AvisoVersion(int version, bool instalada)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    actualizada = instalada;
                    btnActualizar.Text = instalada ? "Reiniciar para usar la V" + version : "Descargar la V" + version;
                    btnActualizar.Visible = true;
                });
            }
            catch (InvalidOperationException) { }   // la ventana ya se cerró
        }

        // ---- construcción

        ListView Lista()
        {
            ListView lv = new ListView();
            lv.View = View.Details; lv.FullRowSelect = true; lv.HideSelection = false; lv.MultiSelect = false;
            lv.BorderStyle = BorderStyle.FixedSingle; lv.Font = UI.Base; lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            ImageList il = new ImageList(); il.ImageSize = new Size(1, UI.S(26)); lv.SmallImageList = il;
            lv.Resize += delegate { AjustarUltima(lv); };
            return lv;
        }

        static void Col(ListView lv, string t, int w, bool derecha)
        {
            lv.Columns.Add(t, UI.S(w), derecha ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        }

        static void AjustarUltima(ListView lv)
        {
            if (lv.Columns.Count == 0) return;
            int usado = 0;
            for (int i = 0; i < lv.Columns.Count - 1; i++) usado += lv.Columns[i].Width;
            int w = lv.ClientSize.Width - usado - 2;
            lv.Columns[lv.Columns.Count - 1].Width = Math.Max(UI.S(120), w);
        }

        BufPanel Flujo()
        {
            BufPanel f = new BufPanel();
            f.Dock = DockStyle.Fill; f.AutoScroll = true; f.FlowDirection = FlowDirection.TopDown; f.WrapContents = false;
            f.Padding = new Padding(UI.S(16), UI.S(14), UI.S(16), UI.S(6)); f.BackColor = UI.Bg;
            f.ClientSizeChanged += delegate { AjustarCards(f); };
            return f;
        }

        Label Vacio(string t)
        {
            Label l = UI.Lbl(t, UI.Base, UI.Muted);
            l.Dock = DockStyle.Fill; l.TextAlign = ContentAlignment.MiddleCenter;
            return l;
        }

        void CrearPaginas()
        {
            for (int i = 0; i < 5; i++)
            {
                paginas[i] = new Panel(); paginas[i].Dock = DockStyle.Fill; paginas[i].BackColor = UI.Bg; paginas[i].Visible = false;
                contenido.Controls.Add(paginas[i]);
            }
            // 0: deudas activas
            flowDeudas = Flujo();
            vacioDeudas = Vacio("No tienes deudas activas.\nUsa \"+ Añadir nueva deuda\" para registrar una.");
            paginas[0].Controls.Add(flowDeudas); paginas[0].Controls.Add(vacioDeudas);
            // 1: gastos fijos
            flowFijos = Flujo();
            vacioFijos = Vacio("No tienes gastos fijos.\nUsa \"+ Añadir gasto fijo\" para registrar uno.");
            paginas[1].Controls.Add(flowFijos); paginas[1].Controls.Add(vacioFijos);

            // 2: total a pagar en el mes
            totalMes = new TotalPanel();
            paginas[2].AutoScroll = true; paginas[2].Controls.Add(totalMes);

            // 3: histórico de deudas pagadas
            Panel p = paginas[3]; p.Padding = new Padding(UI.S(16), UI.S(6), UI.S(16), UI.S(12));
            lvPagadas = Lista();
            Col(lvPagadas, "Deuda", 220, false); Col(lvPagadas, "Valor pagado", 130, true); Col(lvPagadas, "Abonos", 80, true);
            Col(lvPagadas, "Primer abono", 120, false); Col(lvPagadas, "Pagada el", 120, false); Col(lvPagadas, "Nota", 200, false);
            lvPagadas.Dock = DockStyle.Fill;
            lvPagadas.SelectedIndexChanged += delegate { LlenarDetalle(); };
            Panel abajo = new Panel(); abajo.Dock = DockStyle.Bottom; abajo.Height = UI.S(250); abajo.BackColor = UI.Bg;
            lvDet = Lista();
            Col(lvDet, "Fecha", 120, false); Col(lvDet, "Tipo de pago", 180, false); Col(lvDet, "Valor", 130, true); Col(lvDet, "Nota", 200, false);
            lvDet.Dock = DockStyle.Fill;
            lblDet = UI.Lbl("", UI.Bold, UI.Ink); lblDet.Dock = DockStyle.Top; lblDet.Height = UI.S(38);
            Panel pb = new Panel(); pb.Dock = DockStyle.Bottom; pb.Height = UI.S(46); pb.BackColor = UI.Bg;
            btnBorrarHist = new Btn("Eliminar del histórico", BK.Danger, 180);
            btnBorrarHist.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnBorrarHist.Location = new Point(pb.Width - btnBorrarHist.Width, pb.Height - btnBorrarHist.Height);
            btnBorrarHist.Click += delegate { BorrarHistorico(); };
            pb.Controls.Add(btnBorrarHist);
            abajo.Controls.Add(lvDet); abajo.Controls.Add(pb); abajo.Controls.Add(lblDet);
            lblHist = UI.Lbl("", UI.Base, UI.Muted); lblHist.Dock = DockStyle.Top; lblHist.Height = UI.S(38);
            p.Controls.Add(lvPagadas); p.Controls.Add(abajo); p.Controls.Add(lblHist);

            // 4: todos los abonos
            Panel m = paginas[4]; m.Padding = new Padding(UI.S(16), UI.S(6), UI.S(16), UI.S(12));
            lvMovs = Lista();
            Col(lvMovs, "Fecha", 110, false); Col(lvMovs, "Deuda", 200, false); Col(lvMovs, "Tipo de pago", 170, false);
            Col(lvMovs, "Valor", 130, true); Col(lvMovs, "Nota", 200, false);
            lvMovs.Dock = DockStyle.Fill;
            lvMovs.SelectedIndexChanged += delegate { btnBorrarAbono.Enabled = lvMovs.SelectedItems.Count > 0; };
            Panel arriba = new Panel(); arriba.Dock = DockStyle.Top; arriba.Height = UI.S(44); arriba.BackColor = UI.Bg;
            Label lm = UI.Lbl("Mostrar:", UI.Base, UI.Muted); lm.SetBounds(0, UI.S(6), UI.S(62), UI.S(26)); arriba.Controls.Add(lm);
            filtro = new ComboBox(); filtro.DropDownStyle = ComboBoxStyle.DropDownList; filtro.Font = UI.Base;
            filtro.SetBounds(UI.S(64), UI.S(6), UI.S(260), UI.S(26));
            filtro.SelectedIndexChanged += delegate { if (!cargando) LlenarMovs(); };
            arriba.Controls.Add(filtro);
            lblMovTotal = UI.Lbl("", UI.Base, UI.Ink); lblMovTotal.TextAlign = ContentAlignment.MiddleRight;
            lblMovTotal.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            lblMovTotal.SetBounds(arriba.Width - UI.S(420), UI.S(6), UI.S(420), UI.S(26));
            arriba.Controls.Add(lblMovTotal);
            Panel pm = new Panel(); pm.Dock = DockStyle.Bottom; pm.Height = UI.S(46); pm.BackColor = UI.Bg;
            btnBorrarAbono = new Btn("Eliminar abono seleccionado", BK.Danger, 220);
            btnBorrarAbono.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnBorrarAbono.Location = new Point(pm.Width - btnBorrarAbono.Width, pm.Height - btnBorrarAbono.Height);
            btnBorrarAbono.Click += delegate { BorrarAbono(); };
            btnBorrarAbono.Enabled = false;
            pm.Controls.Add(btnBorrarAbono);
            m.Controls.Add(lvMovs); m.Controls.Add(pm); m.Controls.Add(arriba);
        }

        void UbicarTabs()
        {
            int x = UI.S(16);
            for (int i = 0; i < 5; i++)
            {
                int w = TextRenderer.MeasureText(tabs[i].Text, UI.Bold).Width + UI.S(26);
                tabs[i].SetBounds(x, UI.S(8), w, tabBar.Height - UI.S(9));
                x += w + UI.S(4);
            }
            btnNuevo.Location = new Point(tabBar.Width - UI.S(16) - btnNuevo.Width, UI.S(7));
        }

        void AjustarCards(FlowLayoutPanel f)
        {
            int w = f.ClientSize.Width - f.Padding.Horizontal;
            if (w < UI.S(200)) return;
            f.SuspendLayout();
            foreach (Control c in f.Controls) if (c.Width != w) c.Width = w;
            f.ResumeLayout();
        }

        // ---- datos -> pantalla

        public void Filtrar(int q)
        {
            quincena = q; resumen.Sel = q;
            for (int i = 0; i < 3; i++) { btnQ[i].Kind = i == q ? BK.Primary : BK.Secondary; btnQ[i].Invalidate(); }
            Recargar();
        }

        bool EnFiltro(Concepto c) { return quincena == 0 || (Store.Quincenas(c, DateTime.Now) & quincena) != 0; }

        // los pagos marcados en gastos fijos no son abonos a deudas: solo pintan la tarjeta
        bool EnFiltro(Abono a, Concepto c) { return c != null && !c.EsDeuda ? false : quincena == 0 || (Store.QuincenaAbono(a, c, DateTime.Now) & quincena) != 0; }

        string DeQuincena { get { return quincena == 0 ? "" : " en la quincena " + (quincena == 1 ? "15" : "30"); } }

        public void Recargar()
        {
            cargando = true;
            PonerFecha();
            List<Concepto> act = Store.DeudasActivas().Where(EnFiltro).ToList(), fij = Store.Fijos().Where(EnFiltro).ToList(), pag = Store.DeudasPagadas().Where(EnFiltro).ToList();

            vacioDeudas.Text = "No tienes deudas activas" + DeQuincena + ".\nUsa \"+ Añadir nueva deuda\" para registrar una.";
            vacioFijos.Text = "No tienes gastos fijos" + DeQuincena + ".\nUsa \"+ Añadir gasto fijo\" para registrar uno.";
            LlenarFlujo(flowDeudas, act, vacioDeudas);
            LlenarFlujo(flowFijos, fij, vacioFijos);

            tabs[0].Text = "Deudas activas (" + act.Count + ")";
            tabs[1].Text = "Gastos fijos (" + fij.Count + ")";
            tabs[2].Text = "Total mes"; totalMes.Mostrar(quincena);
            tabs[3].Text = "Deudas pagadas (" + pag.Count + ")";
            Dictionary<int, Concepto> porId = Store.D.Conceptos.ToDictionary(c => c.Id);
            tabs[4].Text = "Abonos (" + Store.D.Abonos.Count(a => EnFiltro(a, porId.ContainsKey(a.ConceptoId) ? porId[a.ConceptoId] : null)) + ")";
            UbicarTabs();

            // histórico
            int selId = lvPagadas.SelectedItems.Count > 0 ? ((Concepto)lvPagadas.SelectedItems[0].Tag).Id : -1;
            lvPagadas.BeginUpdate(); lvPagadas.Items.Clear();
            long totalPag = 0;
            foreach (Concepto c in pag.OrderByDescending(x => Store.FechaPago(x)).ThenBy(x => x.Nombre))
            {
                long ab = Store.Abonado(c); totalPag += ab;
                int n = Store.D.Abonos.Count(a => a.ConceptoId == c.Id);
                ListViewItem it = new ListViewItem(new string[] { c.Nombre, UI.Money(ab), n.ToString(), UI.Fecha(Store.PrimerAbono(c)), UI.Fecha(Store.FechaPago(c)), c.Nota ?? "" });
                it.Tag = c;
                lvPagadas.Items.Add(it);
                if (c.Id == selId) it.Selected = true;
            }
            lvPagadas.EndUpdate();
            if (lvPagadas.SelectedItems.Count == 0 && lvPagadas.Items.Count > 0) lvPagadas.Items[0].Selected = true;
            lblHist.Text = pag.Count == 0 ? (quincena == 0 ? "Aquí aparecerán las deudas cuando termines de pagarlas." : "No hay deudas pagadas" + DeQuincena + ".")
                : (pag.Count == 1 ? "1 deuda pagada" : pag.Count + " deudas pagadas") + "   ·   total pagado: " + UI.Money(totalPag);
            LlenarDetalle();

            // filtro de abonos
            int fId = filtro.SelectedItem != null ? ((Opcion)filtro.SelectedItem).Id : 0;
            filtro.Items.Clear();
            Opcion todas = new Opcion(); todas.Id = 0; todas.Texto = "Todas las deudas"; filtro.Items.Add(todas);
            foreach (Concepto c in Store.D.Conceptos.Where(x => x.EsDeuda).OrderBy(x => x.Nombre))
            {
                Opcion o = new Opcion(); o.Id = c.Id; o.Texto = c.Nombre + (Store.Pagada(c) ? " (pagada)" : "");
                filtro.Items.Add(o);
            }
            SeleccionarFiltro(fId);
            cargando = false;
            LlenarMovs();
            resumen.Invalidate();
        }

        void SeleccionarFiltro(int id)
        {
            filtro.SelectedIndex = 0;
            for (int i = 0; i < filtro.Items.Count; i++)
                if (((Opcion)filtro.Items[i]).Id == id) { filtro.SelectedIndex = i; break; }
        }

        void LlenarFlujo(FlowLayoutPanel f, List<Concepto> lista, Label vacio)
        {
            Point scroll = f.AutoScrollPosition;
            f.SuspendLayout();
            List<Control> viejos = f.Controls.Cast<Control>().ToList();
            f.Controls.Clear();
            foreach (Control v in viejos) v.Dispose();
            int w = Math.Max(UI.S(200), f.ClientSize.Width - f.Padding.Horizontal);
            // una sección por quincena; lo que tiene cuota en las dos sale en las dos
            foreach (int q in new int[] { 1, 2, 0 })
            {
                if (quincena != 0 && q != quincena) continue;
                List<Concepto> grupo = lista.Where(c => { int m = Store.Quincenas(c, DateTime.Now); return q == 0 ? m == 0 : (m & q) != 0; }).ToList();
                if (grupo.Count == 0) continue;
                Label t = UI.Lbl(TituloSeccion(q, grupo), UI.Bold, q == 0 ? UI.Muted : UI.Accent);
                t.Width = w; t.Height = UI.S(26); t.Margin = new Padding(0, 0, 0, UI.S(4));
                f.Controls.Add(t);
                foreach (Concepto c in grupo)
                {
                    DebtCard card = new DebtCard(c, q, this);
                    card.Width = w;
                    f.Controls.Add(card);
                }
            }
            f.ResumeLayout();
            f.Visible = lista.Count > 0;
            vacio.Visible = lista.Count == 0;
            f.AutoScrollPosition = new Point(0, -scroll.Y);
            AjustarCards(f);
        }

        static string TituloSeccion(int q, List<Concepto> grupo)
        {
            if (q == 0) return "SIN QUINCENA   ·   ponle una cuota con Editar para ubicarla en la 15 o la 30";
            long total = 0;
            foreach (Concepto c in grupo)
            {
                long a, b; Store.PagoDelMes(c, DateTime.Now, out a, out b);
                total += q == 1 ? a : b;
            }
            return "QUINCENA " + (q == 1 ? "15" : "30") + "   ·   " + UI.Money(total) + " este mes   ·   se paga el " + Store.DiaPago(q, DateTime.Now).ToString("dddd dd'/'MM", UI.Es);
        }

        void LlenarDetalle()
        {
            lvDet.BeginUpdate(); lvDet.Items.Clear();
            Concepto c = lvPagadas.SelectedItems.Count > 0 ? (Concepto)lvPagadas.SelectedItems[0].Tag : null;
            if (c != null)
                foreach (Abono a in Store.AbonosDe(c))
                    lvDet.Items.Add(new ListViewItem(new string[] { UI.Fecha(a.Fecha), a.Tipo ?? "", UI.Money(a.Valor), a.Nota ?? "" }));
            lvDet.EndUpdate();
            lblDet.Text = c == null ? "" : "Abonos de " + c.Nombre;
            btnBorrarHist.Enabled = c != null;
        }

        void LlenarMovs()
        {
            int id = filtro.SelectedItem != null ? ((Opcion)filtro.SelectedItem).Id : 0;
            Dictionary<int, Concepto> porId = Store.D.Conceptos.ToDictionary(c => c.Id);
            lvMovs.BeginUpdate(); lvMovs.Items.Clear();
            long total = 0; int n = 0;
            foreach (Abono a in Store.D.Abonos.Where(x => id == 0 || x.ConceptoId == id).OrderByDescending(x => x.Fecha ?? "").ThenByDescending(x => x.Alta))
            {
                Concepto con; porId.TryGetValue(a.ConceptoId, out con);
                if (!EnFiltro(a, con)) continue;
                string nom = con == null ? "(eliminada)" : con.Nombre;
                ListViewItem it = new ListViewItem(new string[] { UI.Fecha(a.Fecha), nom, a.Tipo ?? "", UI.Money(a.Valor), a.Nota ?? "" });
                it.Tag = a;
                lvMovs.Items.Add(it);
                total += a.Valor; n++;
            }
            lvMovs.EndUpdate();
            lblMovTotal.Text = n == 0 ? "Sin abonos registrados" + DeQuincena : (n == 1 ? "1 abono" : n + " abonos") + "   ·   total: " + UI.Money(total);
            btnBorrarAbono.Enabled = false;
        }

        public void SelTab(int i)
        {
            tabActual = i;
            for (int k = 0; k < 5; k++)
            {
                tabs[k].Sel = k == i; tabs[k].Invalidate();
                paginas[k].Visible = k == i;
            }
            btnNuevo.Text = i == 1 ? "+ Añadir gasto fijo" : "+ Añadir nueva deuda";
            btnNuevo.Invalidate();
            if (i == 0) AjustarCards(flowDeudas);
            if (i == 1) AjustarCards(flowFijos);
            if (i == 3) { AjustarUltima(lvPagadas); AjustarUltima(lvDet); }
            if (i == 4) AjustarUltima(lvMovs);
        }

        // ---- acciones

        public void Abonar(Concepto c, int quincena)
        {
            using (AbonoForm f = new AbonoForm(c))
            {
                f.Preferir(quincena);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Abono a = f.Resultado;
                a.Id = Store.NuevoId(); a.Alta = a.Mod = Store.Ahora();
                Store.D.Abonos.Add(a);
                if (!Store.Guardar()) { Store.D.Abonos.Remove(a); return; }
                Recargar();
                if (Store.Pagada(c))
                    MessageBox.Show(this, "¡Terminaste de pagar \"" + c.Nombre + "\"!\n\nLa deuda pasó al histórico de deudas pagadas.",
                        "Deuda pagada", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // Check de un gasto fijo: registra el pago de esa quincena, o lo quita si ya estaba.
        public void MarcarPago(Concepto c, int q)
        {
            EstadoPago p = Store.Pago(c, q, DateTime.Now);
            string copia = Store.ATexto(Store.D);
            if (p.Estado == 2) foreach (Abono x in p.Pagos) Store.Borrar(x);
            else
            {
                Abono a = new Abono();
                a.Id = Store.NuevoId(); a.ConceptoId = c.Id; a.Alta = a.Mod = Store.Ahora();
                a.Fecha = DateTime.Today.ToString("yyyy-MM-dd"); a.Valor = q == 1 ? c.Q15 : c.Q30; a.Tipo = "Cuota quincena " + (q == 1 ? "15" : "30");
                Store.D.Abonos.Add(a);
            }
            if (!Store.Guardar()) Store.D = Store.DeTexto(copia);
            Recargar();
        }

        public void VerAbonos(Concepto c)
        {
            if (Store.AbonosDe(c).Any(a => !EnFiltro(a, c))) Filtrar(0);   // que no falte ninguno
            SeleccionarFiltro(c.Id);
            SelTab(4);
        }

        public void Editar(Concepto c)
        {
            using (ConceptoForm f = new ConceptoForm(c, c.EsDeuda))
            {
                string copia = Store.ATexto(Store.D);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                if (f.Eliminar) Store.Borrar(c);
                else c.Mod = Math.Max(Store.Ahora(), c.Mod + 1);
                if (!Store.Guardar()) Store.D = Store.DeTexto(copia);
                Recargar();
            }
        }

        public void Nuevo(bool esDeuda)
        {
            using (ConceptoForm f = new ConceptoForm(null, esDeuda))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                f.C.Id = Store.NuevoId(); f.C.Alta = f.C.Mod = Store.Ahora();
                Store.D.Conceptos.Add(f.C);
                if (!Store.Guardar()) { Store.D.Conceptos.Remove(f.C); return; }
                if (EnFiltro(f.C)) Recargar(); else Filtrar(0);   // que se vea lo recién añadido
                SelTab(f.C.EsDeuda ? 0 : 1);
            }
        }

        void Ingresos()
        {
            long a = Store.D.IngresoQ15, b = Store.D.IngresoQ30, m = Store.D.IngresoMod;
            using (IngresosForm f = new IngresosForm())
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Store.D.IngresoMod = Math.Max(Store.Ahora(), m + 1);
                if (!Store.Guardar()) { Store.D.IngresoQ15 = a; Store.D.IngresoQ30 = b; Store.D.IngresoMod = m; }
                resumen.Invalidate();
            }
        }

        void BorrarAbono()
        {
            if (lvMovs.SelectedItems.Count == 0) return;
            Abono a = (Abono)lvMovs.SelectedItems[0].Tag;
            Concepto c = Store.D.Conceptos.FirstOrDefault(x => x.Id == a.ConceptoId);
            string msg = "¿Eliminar este abono?\n\n" + (c != null ? c.Nombre : "(deuda eliminada)") + "  ·  " + UI.Fecha(a.Fecha) + "  ·  " + UI.Money(a.Valor);
            if (c != null) msg += "\n\nEl saldo de la deuda volverá a subir " + UI.Money(a.Valor) + "." + (Store.Pagada(c) ? " La deuda saldrá del histórico y quedará activa otra vez." : "");
            if (MessageBox.Show(this, msg, "Eliminar abono", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int pos = Store.D.Abonos.IndexOf(a);
            Store.Borrar(a);
            if (!Store.Guardar()) { Store.D.Abonos.Insert(pos, a); Store.D.Borrados.Remove(a.Id); return; }
            Recargar();
        }

        void BorrarHistorico()
        {
            if (lvPagadas.SelectedItems.Count == 0) return;
            Concepto c = (Concepto)lvPagadas.SelectedItems[0].Tag;
            int n = Store.D.Abonos.Count(a => a.ConceptoId == c.Id);
            string msg = "¿Eliminar \"" + c.Nombre + "\" del histórico?\n\nSe borrará la deuda pagada y sus " + n + (n == 1 ? " abono" : " abonos") +
                " (" + UI.Money(Store.Abonado(c)) + ").\n\nEsta acción no se puede deshacer.";
            if (MessageBox.Show(this, msg, "Eliminar del histórico", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string copia = Store.ATexto(Store.D);
            Store.Borrar(c);
            if (!Store.Guardar()) Store.D = Store.DeTexto(copia);
            Recargar();
        }

        // ---- solo para pruebas: guarda una imagen de la ventana

        public void Capturar(string ruta, int tab, string dlg)
        {
            StartPosition = FormStartPosition.Manual; Location = new Point(40, 40);
            Capturando = true;
            Show(); SelTab(tab); Application.DoEvents();
            Form f = this;
            Concepto c = Store.DeudasActivas().FirstOrDefault();
            if (dlg == "abono" && c != null) f = new AbonoForm(c);
            else if (dlg == "nueva") f = new ConceptoForm(null, true);
            else if (dlg == "unico") { ConceptoForm cf = new ConceptoForm(null, true); cf.PonerTipo(true, true); f = cf; }
            else if (dlg == "abonounico") f = new AbonoForm(Store.DeudasActivas().First(x => Store.EsUnico(x)));
            else if (dlg == "editar" && c != null) f = new ConceptoForm(c, true);
            else if (dlg == "ingresos") f = new IngresosForm();
            else if (dlg == "sync") f = new SyncForm();
            if (f != this) { f.StartPosition = FormStartPosition.Manual; f.Location = new Point(80, 80); f.Show(this); }
            Application.DoEvents(); Thread.Sleep(300); Application.DoEvents();
            using (Bitmap b = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                b.Save(ruta, ImageFormat.Png);
            }
        }
    }

    // ------------------------------------------------------------------ Actualización automática

    // Lee version.txt del repositorio, descarga el .exe nuevo, comprueba su SHA-256 y lo pone en lugar
    // del actual (Windows permite renombrar un .exe en uso). La versión nueva entra al volver a abrir.
    static class Updater
    {
        public const string Repo = "https://github.com/brandon2136gcgc/Control_Gastos";
        public static string Origen = "https://raw.githubusercontent.com/brandon2136gcgc/Control_Gastos/main/";
        public static bool Activo;
        static int ocupado, instalada;

        static string Exe { get { return Application.ExecutablePath; } }
        public static int VersionLocal { get { return new Version(Application.ProductVersion).Major; } }

        // aviso(version, instalada): instalada = false si hay versión nueva pero no se pudo aplicar
        public static void Buscar(Action<int, bool> aviso)
        {
            if (!Activo || Interlocked.Exchange(ref ocupado, 1) == 1) return;
            Thread t = new Thread(delegate()
            {
                int nueva = 0;
                try
                {
                    LimpiarViejos();
                    ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
                    string info = Encoding.UTF8.GetString(Bajar("version.txt"));
                    Match v = Regex.Match(info, @"(?m)^version=(\d{1,6})\s*$");
                    Match f = Regex.Match(info, @"(?m)^file=(versiones/ControlGastos-V\d+\.exe)\s*$");
                    Match h = Regex.Match(info, @"(?m)^sha256=([0-9A-Fa-f]{64})\s*$");
                    if (!v.Success || !f.Success || !h.Success) throw new InvalidDataException("version.txt no es válido.");
                    int remota = int.Parse(v.Groups[1].Value);
                    if (remota <= Math.Max(VersionLocal, instalada)) { Log("Al día (V" + remota + ")."); return; }
                    nueva = remota;
                    byte[] exe = Bajar(f.Groups[1].Value);
                    string hash;
                    using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(exe)).Replace("-", "");
                    if (!string.Equals(hash, h.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("La descarga no coincide con la huella publicada.");
                    Reemplazar(exe);
                    instalada = nueva;
                    Log("Instalada V" + nueva + " (antes V" + VersionLocal + ").");
                    aviso(nueva, true);
                }
                catch (Exception ex)
                {
                    Log("Error: " + ex.Message);
                    // sin internet no se molesta; si ya se sabe que hay versión nueva, se ofrece bajarla a mano
                    if (nueva > 0) aviso(nueva, false);
                }
                finally { Interlocked.Exchange(ref ocupado, 0); }
            });
            t.IsBackground = true;
            t.Start();
        }

        static byte[] Bajar(string ruta)
        {
            using (WebClient w = new WebClient())
            {
                if (w.Proxy != null) w.Proxy.Credentials = CredentialCache.DefaultCredentials;
                return w.DownloadData(Origen + ruta);
            }
        }

        static void Reemplazar(byte[] datos)
        {
            string nuevo = Exe + ".nuevo", viejo = Exe + ".old" + DateTime.Now.Ticks;
            File.WriteAllBytes(nuevo, datos);
            File.Move(Exe, viejo);
            try { File.Move(nuevo, Exe); }
            catch
            {
                File.Move(viejo, Exe);
                throw;
            }
        }

        static void LimpiarViejos()
        {
            // tras reiniciar, el .exe anterior sigue bloqueado hasta que su proceso termina: se reintenta
            for (int i = 0; i < 5; i++)
            {
                bool quedan = false;
                foreach (string f in Directory.GetFiles(Path.GetDirectoryName(Exe), Path.GetFileName(Exe) + ".*"))
                    if (Regex.IsMatch(f, @"\.exe\.(old\d+|nuevo)$", RegexOptions.IgnoreCase))
                        try { File.Delete(f); } catch { quedan = true; }
                if (!quedan) return;
                Thread.Sleep(1000);
            }
        }

        static void Log(string s)
        {
            try
            {
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(Store.Ruta), "actualizacion.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + "\r\n", Encoding.UTF8);
            }
            catch { }
        }
    }

    static class Program
    {
        public static string[] Args = new string[0];

        // Abre la versión recién instalada; la nueva espera a que esta ventana termine de cerrarse.
        public static void Reiniciar(Form f)
        {
            StringBuilder sb = new StringBuilder("/reinicio");
            foreach (string a in Args) if (a != "/reinicio") sb.Append(" \"" + a + "\"");
            Process.Start(Application.ExecutablePath, sb.ToString());
            f.Close();
        }

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) UI.K = g.DpiX / 96f;

            Args = args;
            bool reinicio = false, origen = false;
            string captura = null, dlg = null; int tab = 0, q = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "/icono" && i + 1 < args.Length) { UI.GuardarIcono(args[i + 1]); return; }
                if (a == "/desinstalar") { Instalada.Desinstalar(args.Any(x => x.ToLowerInvariant() == "/silencioso")); return; }
                if (a == "/datos" && i + 1 < args.Length) { Store.Ruta = args[++i]; Store.Prueba = true; }
                else if (a == "/api" && i + 1 < args.Length) Sync.Api = args[++i];
                else if (a == "/captura" && i + 1 < args.Length) captura = args[++i];
                else if (a == "/tab" && i + 1 < args.Length) tab = int.Parse(args[++i]);
                else if (a == "/quincena" && i + 1 < args.Length) q = int.Parse(args[++i]) == 15 ? 1 : 2;
                else if (a == "/dlg" && i + 1 < args.Length) dlg = args[++i];
                else if (a == "/origen" && i + 1 < args.Length) { Updater.Origen = args[++i]; origen = true; }
                else if (a == "/reinicio") reinicio = true;
            }
            // con datos de prueba no se actualiza, salvo que se indique el origen
            Updater.Activo = captura == null && (Store.Ruta == null || origen);

            bool unica = true;
            Mutex m = null;
            if (captura == null && Store.Ruta == null) m = new Mutex(true, "ControlGastos_UnaSolaVentana", out unica);
            if (!unica && reinicio)
            {
                try { unica = m.WaitOne(15000); } catch (AbandonedMutexException) { unica = true; }
            }
            if (!unica)
            {
                MessageBox.Show("Control de gastos ya está abierto.", "Control de gastos", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!Store.Cargar()) return;
            Instalada.AnotarVersion();
            if (!Store.Prueba || Sync.Api.StartsWith("http://127.0.0.1")) Sync.CargarToken();
            MainForm f = new MainForm();
            if (q != 0) f.Filtrar(q);
            if (captura != null) { f.Capturar(captura, tab, dlg); return; }
            Application.Run(f);
            Sync.Terminar();
            GC.KeepAlive(m);
        }
    }
}
