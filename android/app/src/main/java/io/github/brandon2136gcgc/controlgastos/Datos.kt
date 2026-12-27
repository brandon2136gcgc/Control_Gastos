package io.github.brandon2136gcgc.controlgastos

import org.json.JSONArray
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Locale

// Mismo formato y mismas reglas que la app de Windows (ControlGastos.cs y Sync.cs).
// casos.txt, generado por el .exe, comprueba que las dos mezclan igual.

data class Concepto(
    var id: Int = 0, var nombre: String = "", var esDeuda: Boolean = false, var inicial: Long = 0,
    var q15: Long = 0, var q30: Long = 0, var vence: String = "", var creada: String = "", var nota: String = "",
    var alta: Long = 0, var mod: Long = 0
) {
    val unico get() = esDeuda && vence.isNotEmpty()
    fun clave() = listOf("C", id, nombre, if (esDeuda) "1" else "0", inicial, q15, q30, vence, creada, nota, alta, mod).joinToString(SEP)
}

data class Abono(
    var id: Int = 0, var conceptoId: Int = 0, var fecha: String = "", var valor: Long = 0,
    var tipo: String = "", var nota: String = "", var alta: Long = 0, var mod: Long = 0
) {
    fun clave() = listOf("A", id, conceptoId, fecha, valor, tipo, nota, alta, mod).joinToString(SEP)
}

/** Cómo va el pago de una quincena: 0 todavía no toca, 1 toca pagar (rojo), 2 pagada (verde). */
class EstadoPago(val estado: Int, val vence: String = "", val pagos: List<Abono> = emptyList())

/** Una línea de "Total mes": lo que hay que pagar de un concepto en una quincena de este mes. */
class PagoMes(val c: Concepto, val valor: Long, val estado: Int)

const val SEP = "\u001f"

class Datos {
    var version = FORMATO
    var ingresoQ15 = 0L
    var ingresoQ30 = 0L
    var ingresoMod = 0L
    var conceptos: MutableList<Concepto> = ArrayList()
    var abonos: MutableList<Abono> = ArrayList()
    var borrados: MutableList<Int> = ArrayList()

    fun canon(): String {
        val sb = StringBuilder()
        sb.append(listOf("I", ingresoQ15, ingresoQ30, ingresoMod).joinToString(SEP)).append('\n')
        conceptos.sortedBy { it.id }.forEach { sb.append(it.clave()).append('\n') }
        abonos.sortedBy { it.id }.forEach { sb.append(it.clave()).append('\n') }
        borrados.distinct().sorted().forEach { sb.append("B").append(SEP).append(it).append('\n') }
        return sb.toString()
    }

    fun aTexto(): String {
        val o = JSONObject()
        o.put("Version", FORMATO).put("IngresoQ15", ingresoQ15).put("IngresoQ30", ingresoQ30).put("IngresoMod", ingresoMod)
        val cs = JSONArray()
        for (c in conceptos) cs.put(JSONObject().put("Id", c.id).put("Nombre", c.nombre).put("EsDeuda", c.esDeuda).put("Inicial", c.inicial)
            .put("Q15", c.q15).put("Q30", c.q30).put("Vence", c.vence).put("Creada", c.creada).put("Nota", c.nota).put("Alta", c.alta).put("Mod", c.mod))
        val ab = JSONArray()
        for (a in abonos) ab.put(JSONObject().put("Id", a.id).put("ConceptoId", a.conceptoId).put("Fecha", a.fecha).put("Valor", a.valor)
            .put("Tipo", a.tipo).put("Nota", a.nota).put("Alta", a.alta).put("Mod", a.mod))
        val bo = JSONArray()
        for (b in borrados) bo.put(b)
        return o.put("Conceptos", cs).put("Abonos", ab).put("Borrados", bo).toString()
    }

    // ---- cálculos

    fun abonosDe(c: Concepto) = abonos.filter { it.conceptoId == c.id }.sortedWith(POR_FECHA)
    fun abonado(c: Concepto): Long = abonos.filter { it.conceptoId == c.id }.sumOf { it.valor }
    fun saldo(c: Concepto): Long = maxOf(0L, c.inicial - abonado(c))
    fun pagada(c: Concepto) = c.esDeuda && saldo(c) <= 0
    fun deudasActivas() = conceptos.filter { it.esDeuda && !pagada(it) }
    fun deudasPagadas() = conceptos.filter { pagada(it) }.sortedWith(compareByDescending<Concepto> { fechaPago(it) }.thenBy { it.nombre })
    fun fijos() = conceptos.filter { !it.esDeuda }
    fun vigentes() = conceptos.filter { !pagada(it) }
    fun fechaPago(c: Concepto): String = abonos.filter { it.conceptoId == c.id }.maxOfOrNull { it.fecha } ?: ""

    /** Lo que toca pagar este mes en cada quincena. Un pago único cuenta por su saldo solo en el mes en que
     *  vence; si ya venció, cuenta en la quincena actual hasta que se pague. hoy = yyyy-MM-dd */
    fun pagoDelMes(c: Concepto, hoy: String): Pair<Long, Long> {
        if (!c.unico) return Pair(c.q15, c.q30)
        val v = if (c.vence < hoy) hoy else c.vence
        if (v.take(7) != hoy.take(7)) return Pair(0L, 0L)
        return if (v.substring(8).toInt() <= 15) Pair(saldo(c), 0L) else Pair(0L, saldo(c))
    }

    /** A qué quincena pertenece: 1 = la del 15, 2 = la del 30, 3 = a las dos, 0 = sin cuota definida.
     *  Un pago único va en la de su fecha; si ya venció, en la actual hasta que se pague. */
    fun quincenas(c: Concepto, hoy: String): Int {
        if (!c.unico) return (if (c.q15 > 0) 1 else 0) or (if (c.q30 > 0) 2 else 0)
        val v = if (c.vence < hoy && !pagada(c)) hoy else c.vence
        return if (v.substring(8).toInt() <= 15) 1 else 2
    }

    /** Día de pago de la quincena en ese mes (yyyy-MM): el 15, o el 30 (en febrero, el último día).
     *  Si cae en fin de semana o festivo, se paga el día hábil anterior. */
    fun diaPago(q: Int, mes: String): String {
        val a = mes.substring(0, 4).toInt()
        val feb = if (a % 4 == 0 && (a % 100 != 0 || a % 400 == 0)) "29" else "28"
        val d = Fmt.cal(mes + "-" + (if (q == 1) "15" else if (mes.substring(5) == "02") feb else "30"))
        while (d.get(Calendar.DAY_OF_WEEK).let { it == Calendar.SATURDAY || it == Calendar.SUNDAY } || Festivos.es(d)) d.add(Calendar.DAY_OF_MONTH, -1)
        return Fmt.iso(d)
    }

    private fun mesAntes(mes: String): String {
        val a = mes.substring(0, 4).toInt(); val m = mes.substring(5, 7).toInt()
        return if (m == 1) "%04d-12".format(java.util.Locale.US, a - 1) else "%04d-%02d".format(java.util.Locale.US, a, m - 1)
    }

    /** Al llegar el día de pago sin registrarlo queda en rojo, aunque cambie el mes, hasta que se registre uno. Pagada queda
     *  en verde hasta que termine el mes. Un pago hecho antes del día cubre la del mes anterior si quedó debiendo; si no,
     *  es un pago adelantado. Mismas reglas que Store.Pago en Windows (estados.txt lo comprueba). */
    fun pago(c: Concepto, q: Int, hoy: String): EstadoPago {
        if (c.unico) return EstadoPago(if (pagada(c)) 2 else if (hoy >= c.vence) 1 else 0, c.vence)
        if (q != 1 && q != 2) return EstadoPago(0)
        val pagos = HashMap<String, MutableList<Abono>>()
        abonos.filter { it.conceptoId == c.id && it.fecha.length == 10 && (quincenaAbono(it, c, hoy) and q) != 0 }
            .sortedWith(compareBy<Abono> { it.fecha }.thenBy { it.alta }.thenBy { it.id })
            .forEach {
                var dia = diaPago(q, it.fecha.take(7))
                val previo = diaPago(q, mesAntes(it.fecha.take(7)))
                if (it.fecha < dia && previo >= c.creada && previo !in pagos) dia = previo
                pagos.getOrPut(dia) { ArrayList() }.add(it)
            }
        val este = diaPago(q, hoy.take(7)); val ant = diaPago(q, mesAntes(hoy.take(7)))
        pagos[este]?.let { return EstadoPago(2, este, it) }
        if (hoy >= este) return EstadoPago(if (este >= c.creada) 1 else 0, este)
        val p = pagos[ant]
        if (p != null) return if (p.any { it.fecha.take(7) == hoy.take(7) }) EstadoPago(2, ant, p) else EstadoPago(0, este)
        return if (ant >= c.creada) EstadoPago(1, ant) else EstadoPago(0, este)
    }

    /** Lo que hay que pagar este mes en esa quincena, deudas y gastos fijos. Suma lo mismo que las tarjetas de arriba. */
    fun totalMes(q: Int, hoy: String): List<PagoMes> = vigentes().mapNotNull { c ->
        val (a, b) = pagoDelMes(c, hoy)
        val v = if (q == 1) a else b
        val e = pago(c, q, hoy)
        // no cuenta un pago atrasado del mes anterior
        if (v <= 0) null else PagoMes(c, v, if (c.unico || e.vence == diaPago(q, hoy.take(7))) e.estado else 0)
    }

    /** Un abono va en la quincena de su cuota; si no la dice, en la de su deuda; si esa no tiene una sola, en la de su fecha. */
    fun quincenaAbono(a: Abono, c: Concepto?, hoy: String): Int {
        if (a.tipo == "Cuota quincena 15") return 1
        if (a.tipo == "Cuota quincena 30") return 2
        val q = if (c == null) 0 else quincenas(c, hoy)
        if (q == 1 || q == 2 || a.fecha.length != 10) return q
        return if (a.fecha.substring(8).toInt() <= 15) 1 else 2
    }

    companion object {
        const val FORMATO = 2
        val POR_FECHA: Comparator<Abono> = compareByDescending<Abono> { it.fecha }.thenByDescending { it.alta }

        private fun JSONObject.txt(k: String): String = if (isNull(k)) "" else optString(k, "")

        fun deTexto(json: String): Datos {
            val o = JSONObject(json)
            val d = Datos()
            d.version = o.optInt("Version", 1)
            d.ingresoQ15 = o.optLong("IngresoQ15"); d.ingresoQ30 = o.optLong("IngresoQ30"); d.ingresoMod = o.optLong("IngresoMod")
            val cs = o.optJSONArray("Conceptos") ?: JSONArray()
            for (i in 0 until cs.length()) {
                val c = cs.getJSONObject(i)
                d.conceptos.add(Concepto(c.getInt("Id"), c.txt("Nombre"), c.optBoolean("EsDeuda"), c.optLong("Inicial"), c.optLong("Q15"), c.optLong("Q30"),
                    c.txt("Vence"), c.txt("Creada"), c.txt("Nota"), c.optLong("Alta"), c.optLong("Mod")))
            }
            val ab = o.optJSONArray("Abonos") ?: JSONArray()
            for (i in 0 until ab.length()) {
                val a = ab.getJSONObject(i)
                d.abonos.add(Abono(a.getInt("Id"), a.optInt("ConceptoId"), a.txt("Fecha"), a.optLong("Valor"), a.txt("Tipo"), a.txt("Nota"), a.optLong("Alta"), a.optLong("Mod")))
            }
            val bo = o.optJSONArray("Borrados") ?: JSONArray()
            for (i in 0 until bo.length()) d.borrados.add(bo.getInt(i))
            return d
        }

        private fun gana(modA: Long, claveA: String, modB: Long, claveB: String) = if (modA != modB) modA > modB else claveA >= claveB

        fun unir(a: Datos, b: Datos): Datos {
            val r = Datos()
            val borr = HashSet<Int>(a.borrados).apply { addAll(b.borrados) }
            val cs = HashMap<Int, Concepto>()
            for (c in a.conceptos + b.conceptos) {
                if (c.id in borr) continue
                val o = cs[c.id]
                if (o == null || !gana(o.mod, o.clave(), c.mod, c.clave())) cs[c.id] = c
            }
            val ab = HashMap<Int, Abono>()
            for (x in a.abonos + b.abonos) {
                if (x.id in borr || x.conceptoId in borr) continue
                val o = ab[x.id]
                if (o == null || !gana(o.mod, o.clave(), x.mod, x.clave())) ab[x.id] = x
            }
            r.conceptos = cs.values.sortedWith(compareBy<Concepto> { it.alta }.thenBy { it.id }).toMutableList()
            r.abonos = ab.values.sortedWith(compareBy<Abono> { it.alta }.thenBy { it.id }).toMutableList()
            r.borrados = borr.sorted().toMutableList()
            val ga = if (a.ingresoMod != b.ingresoMod) a.ingresoMod > b.ingresoMod
                else if (a.ingresoQ15 != b.ingresoQ15) a.ingresoQ15 > b.ingresoQ15 else a.ingresoQ30 >= b.ingresoQ30
            val g = if (ga) a else b
            r.ingresoQ15 = g.ingresoQ15; r.ingresoQ30 = g.ingresoQ30; r.ingresoMod = g.ingresoMod
            return r
        }
    }
}

/** Festivos de Colombia, calculados para cualquier año. Mismos que Store.Festivo en Windows (dias.txt lo comprueba). */
object Festivos {
    private val FIJOS = setOf(101, 501, 720, 807, 1208, 1225)                  // mes y día
    private val LUNES = setOf(106, 319, 629, 709, 815, 1012, 1101, 1111)       // pasan al lunes siguiente (709: Ley 2578 de 2026)
    private val PASCUA = setOf(-3, -2, 43, 64, 71)                             // días desde el domingo de Pascua

    private fun md(c: Calendar) = (c.get(Calendar.MONTH) + 1) * 100 + c.get(Calendar.DAY_OF_MONTH)

    fun es(d: Calendar): Boolean {
        if (md(d) in FIJOS) return true
        if (d.get(Calendar.DAY_OF_WEEK) == Calendar.MONDAY) {
            val x = d.clone() as Calendar
            repeat(7) { if (md(x) in LUNES) return true; x.add(Calendar.DAY_OF_MONTH, -1) }
        }
        return d.get(Calendar.DAY_OF_YEAR) - pascua(d.get(Calendar.YEAR)).get(Calendar.DAY_OF_YEAR) in PASCUA
    }

    private fun pascua(y: Int): Calendar {
        val a = y % 19; val b = y / 100; val c = y % 100
        val h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30
        val l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7
        val n = h + l - 7 * ((a + 11 * h + 22 * l) / 451) + 114
        return Fmt.cal("%04d-%02d-%02d".format(Locale.US, y, n / 31, n % 31 + 1))
    }
}

object Fmt {
    fun miles(v: Long): String {
        val s = Math.abs(v).toString()
        val sb = StringBuilder()
        for (i in s.indices) {
            if (i > 0 && (s.length - i) % 3 == 0) sb.append('.')
            sb.append(s[i])
        }
        return sb.toString()
    }

    fun money(v: Long) = (if (v < 0) "-$ " else "$ ") + miles(v)

    fun iso(c: Calendar): String = String.format(Locale.US, "%04d-%02d-%02d", c.get(Calendar.YEAR), c.get(Calendar.MONTH) + 1, c.get(Calendar.DAY_OF_MONTH))
    fun hoy() = iso(Calendar.getInstance())
    fun cal(iso: String): Calendar = Calendar.getInstance().apply {
        clear(); set(iso.substring(0, 4).toInt(), iso.substring(5, 7).toInt() - 1, iso.substring(8, 10).toInt(), 12, 0)
    }

    fun fecha(iso: String) = if (iso.length == 10) iso.substring(8) + "/" + iso.substring(5, 7) + "/" + iso.substring(0, 4) else "Sin fecha"

    fun mes(iso: String): String = SimpleDateFormat("MMMM 'de' yyyy", Locale("es", "CO")).format(cal(iso).time)

    /** "viernes 29/01" */
    fun diaSemana(iso: String): String = SimpleDateFormat("EEEE dd/MM", Locale("es", "CO")).format(cal(iso).time)

    fun diasPara(iso: String): Int = Math.round((cal(iso).timeInMillis - cal(hoy()).timeInMillis) / 86400000.0).toInt()

    fun textoVence(iso: String): String {
        val d = diasPara(iso)
        return when {
            d == 0 -> "vence hoy"
            d == 1 -> "vence mañana"
            d > 1 -> "faltan $d días"
            d == -1 -> "venció ayer"
            else -> "venció hace ${-d} días"
        }
    }
}
