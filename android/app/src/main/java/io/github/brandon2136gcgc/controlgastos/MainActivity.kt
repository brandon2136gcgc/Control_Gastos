package io.github.brandon2136gcgc.controlgastos

import android.app.Activity
import android.app.AlertDialog
import android.app.DatePickerDialog
import android.app.Dialog
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.content.res.ColorStateList
import android.net.Uri
import android.os.Bundle
import android.text.Editable
import android.text.InputFilter
import android.text.InputType
import android.text.TextUtils
import android.text.TextWatcher
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.HorizontalScrollView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale

private val FONDO = Color.rgb(242, 244, 248)
private val TINTA = Color.rgb(28, 36, 48)
private val GRIS = Color.rgb(104, 115, 132)
private val BORDE = Color.rgb(222, 227, 235)
private val AZUL = Color.rgb(37, 99, 235)
private val SUAVE = Color.rgb(234, 241, 255)
private val VERDE = Color.rgb(22, 150, 72)
private val ROJO = Color.rgb(214, 48, 49)
private val NARANJA = Color.rgb(180, 95, 6)
private val OSCURO = Color.rgb(24, 33, 52)
private const val LLENO = ViewGroup.LayoutParams.MATCH_PARENT
private const val JUSTO = ViewGroup.LayoutParams.WRAP_CONTENT

class MainActivity : Activity() {
    private lateinit var cuerpo: LinearLayout
    private lateinit var scroll: ScrollView
    private lateinit var btnSync: TextView
    private lateinit var btnNuevo: TextView
    private lateinit var subtitulo: TextView
    private lateinit var franja: TextView
    private var tab = 0
    private var filtro = 0
    private var quincena = 0          // 0 todo el mes, 1 la del 15, 2 la del 30
    private var dia = ""              // si cambia el día con la app abierta, se vuelve a pintar
    private var abierta = 0           // deuda pagada con sus abonos a la vista

    // ------------------------------------------------------------ piezas

    private fun dp(v: Int) = (v * resources.displayMetrics.density + 0.5f).toInt()

    private fun forma(relleno: Int, borde: Int = relleno, radio: Int = 10, ancho: Int = 1) = GradientDrawable().apply {
        setColor(relleno); cornerRadius = dp(radio).toFloat(); setStroke(dp(ancho), borde)
    }

    private fun texto(t: String, tam: Float = 14f, color: Int = TINTA, negrita: Boolean = false) = TextView(this).apply {
        text = t; textSize = tam; setTextColor(color)
        if (negrita) setTypeface(typeface, Typeface.BOLD)
    }

    private fun boton(t: String, principal: Boolean = false, color: Int = TINTA, clic: () -> Unit) = texto(t, 14f, if (principal) Color.WHITE else color, true).apply {
        gravity = Gravity.CENTER
        minHeight = dp(44)
        setPadding(dp(14), dp(8), dp(14), dp(8))
        val base = if (principal) forma(AZUL, AZUL, 8) else forma(Color.WHITE, if (color == ROJO) Color.rgb(240, 180, 180) else Color.rgb(205, 212, 223), 8)
        background = RippleDrawable(ColorStateList.valueOf(0x22000000), base, null)
        isClickable = true
        setOnClickListener { clic() }
    }

    private fun fila(vararg v: View) = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        v.forEach { addView(it) }
    }

    private fun columna(vararg v: View) = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        v.forEach { addView(it) }
    }

    private fun lp(w: Int = LLENO, h: Int = JUSTO, peso: Float = 0f, arriba: Int = 0, izq: Int = 0) =
        LinearLayout.LayoutParams(if (peso > 0) 0 else w, h, peso).apply { topMargin = dp(arriba); leftMargin = dp(izq) }

    /** Tarjeta roja si toca pagar, verde si ya se pagó. */
    private fun tarjetaPago(p: EstadoPago) = tarjeta().apply {
        if (p.estado == 1) background = forma(Color.rgb(254, 240, 240), ROJO, 10, 2)
        if (p.estado == 2) background = forma(Color.rgb(235, 250, 240), VERDE, 10, 2)
    }

    private fun avisoPago(p: EstadoPago, deuda: Boolean): TextView? = if (p.estado == 0) null else texto(
        if (p.estado == 2) (if (deuda) "✓ Pagada" else "✓ Pagado") + " · quincena del " + Fmt.fecha(p.vence).take(5)
        else if (p.vence == Fmt.hoy()) "Toca pagar hoy" else "Pendiente desde el " + Fmt.fecha(p.vence), 13f, if (p.estado == 1) ROJO else VERDE, true)

    /** Check de un gasto fijo: registra el pago de esa quincena, o lo quita si ya estaba. */
    private fun marcarPago(id: Int, q: Int) = guardar { d ->
        val c = d.conceptos.firstOrNull { it.id == id } ?: return@guardar
        val p = d.pago(c, q, Fmt.hoy())
        val t = System.currentTimeMillis()
        if (p.estado == 2) p.pagos.forEach { Store.borrarAbono(d, it.id) }
        else d.abonos.add(Abono(Store.nuevoId(d), id, Fmt.hoy(), if (q == 1) c.q15 else c.q30, "Cuota quincena " + (if (q == 1) "15" else "30"), "", t, t))
    }

    private fun tarjeta() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(14), dp(12), dp(14), dp(12))
        background = forma(Color.WHITE, BORDE)
    }

    private fun aviso(titulo: String, msg: String) {
        AlertDialog.Builder(this).setTitle(titulo).setMessage(msg).setPositiveButton("Entendido", null).show()
    }

    private fun confirmar(titulo: String, msg: String, si: String, accion: () -> Unit) {
        AlertDialog.Builder(this).setTitle(titulo).setMessage(msg).setNegativeButton("Cancelar", null)
            .setPositiveButton(si) { _, _ -> accion() }.show()
    }

    /** Guarda un cambio; si falla lo dice y devuelve false. */
    private fun guardar(accion: (Datos) -> Unit): Boolean = try {
        Store.cambiar(accion)
        true
    } catch (e: Exception) {
        aviso("No se pudo guardar", e.message ?: e.toString())
        false
    }

    // ------------------------------------------------------------ pantalla

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        tab = b?.getInt("tab") ?: 0
        quincena = b?.getInt("quincena") ?: 0
        try {
            Store.abrir(applicationContext)
        } catch (e: Exception) {
            setContentView(texto("No se pudieron leer los datos guardados y no se tocó nada para no perderlos.\n\n${e.message}", 15f).apply { setPadding(dp(24), dp(48), dp(24), dp(24)) })
            return
        }
        val cab = LinearLayout(this).apply {
            setBackgroundColor(OSCURO)
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(16), dp(12), dp(12), dp(12))
        }
        subtitulo = texto("", 12f, Color.rgb(170, 184, 208))
        cab.addView(columna(texto("Control de gastos", 20f, Color.WHITE, true), subtitulo, texto("Versión " + BuildConfig.VERSION_NAME, 11f, Color.rgb(170, 184, 208))), lp(peso = 1f))
        fun oscuro(t: String, clic: () -> Unit) = texto(t, 13f, Color.WHITE, true).apply {
            gravity = Gravity.CENTER; minHeight = dp(40)
            setPadding(dp(11), dp(6), dp(11), dp(6))
            background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), forma(Color.rgb(38, 50, 74), Color.rgb(70, 84, 112), 8), null)
            setOnClickListener { clic() }
        }
        btnSync = oscuro("Sincronizar") { dialogoSync() }
        cab.addView(oscuro("Ingresos") { dialogoIngresos() }, lp(JUSTO))
        cab.addView(btnSync, lp(JUSTO, izq = 6))

        franja = texto("", 13f, AZUL, true).apply { setBackgroundColor(SUAVE); setPadding(dp(16), dp(8), dp(16), dp(8)) }
        cuerpo = columna().apply { setPadding(dp(14), dp(12), dp(14), dp(16)) }
        scroll = ScrollView(this).apply { isFillViewport = true; addView(cuerpo) }
        btnNuevo = boton("", true) { dialogoConcepto(null, tab != 1) }
        val pie = FrameLayout(this).apply { setPadding(dp(14), dp(8), dp(14), dp(10)); addView(btnNuevo, FrameLayout.LayoutParams(LLENO, dp(48))) }
        setContentView(columna().apply {
            setBackgroundColor(FONDO)
            addView(cab, lp()); addView(franja, lp()); addView(scroll, lp(h = 0).apply { weight = 1f; height = 0 }); addView(pie, lp())
        })
        pintar()
    }

    override fun onSaveInstanceState(o: Bundle) { super.onSaveInstanceState(o); o.putInt("tab", tab); o.putInt("quincena", quincena) }

    override fun onStart() {
        super.onStart()
        if (!::cuerpo.isInitialized) return
        Store.alCambiar = { pintar() }
        Sync.alCambiar = { pintarSync() }
        Updater.alCambiar = { pintarSync() }
        pintar()
        Sync.iniciar(applicationContext)
        Updater.buscar(applicationContext)
    }

    override fun onStop() {
        super.onStop()
        Store.alCambiar = null; Sync.alCambiar = null; Updater.alCambiar = null
        Sync.pausar()
    }

    private fun pintarSync() {
        if (dia != Fmt.hoy()) return pintar()
        btnSync.text = when {
            Sync.token == null -> "Sincronizar"
            Sync.estado == Sync.Estado.AL_DIA -> "Sincronizado"
            Sync.estado == Sync.Estado.SIN_CONEXION -> "Sin conexión"
            Sync.estado == Sync.Estado.ERROR -> "Revisar"
            else -> "Enviando…"
        }
        franja.text = Updater.nota
        franja.visibility = if (Updater.nota.isEmpty()) View.GONE else View.VISIBLE
    }

    private fun irA(t: Int) { tab = t; pintar(); scroll.scrollTo(0, 0) }

    private fun filtrar(q: Int) { quincena = q; pintar() }

    private fun enFiltro(d: Datos, c: Concepto) = quincena == 0 || (d.quincenas(c, Fmt.hoy()) and quincena) != 0

    private fun enFiltro(d: Datos, a: Abono, c: Concepto?) = (c == null || c.esDeuda) && (quincena == 0 || (d.quincenaAbono(a, c, Fmt.hoy()) and quincena) != 0)   // los checks de gastos fijos no son abonos a deudas

    private fun abonosVisibles(d: Datos): List<Abono> {
        val porId = d.conceptos.associateBy { it.id }
        return d.abonos.filter { enFiltro(d, it, porId[it.conceptoId]) }
    }

    private fun deQuincena() = when (quincena) { 1 -> " en la quincena 15"; 2 -> " en la quincena 30"; else -> "" }

    /** Una sección por quincena; lo que tiene cuota en las dos sale en las dos. */
    private fun secciones(d: Datos, l: List<Concepto>, tarjeta: (Concepto, Int) -> View) {
        for (q in listOf(1, 2, 0)) {
            if (quincena != 0 && q != quincena) continue
            val g = l.filter { val m = d.quincenas(it, Fmt.hoy()); if (q == 0) m == 0 else (m and q) != 0 }
            if (g.isEmpty()) continue
            val total = g.sumOf { val (a, b) = d.pagoDelMes(it, Fmt.hoy()); if (q == 1) a else b }
            cuerpo.addView(texto(if (q == 0) "SIN QUINCENA · ponle una cuota con Editar" else "QUINCENA ${if (q == 1) "15" else "30"} · ${Fmt.money(total)} este mes\nSe paga el ${Fmt.diaSemana(d.diaPago(q, Fmt.hoy().take(7)))}", 13f, if (q == 0) GRIS else AZUL, true), lp(arriba = 16))
            g.forEach { cuerpo.addView(tarjeta(it, q), lp(arriba = 8)) }
        }
    }

    private fun pintar() {
        dia = Fmt.hoy()
        val d = Store.d
        val y = scroll.scrollY
        val hoy = Calendar.getInstance()
        val primera = hoy.get(Calendar.DAY_OF_MONTH) <= 15
        subtitulo.text = Fmt.mes(Fmt.hoy()).replaceFirstChar { it.uppercase() } + " · quincena " + (if (primera) "15" else "30")
        btnNuevo.text = if (tab == 1) "+ Añadir gasto fijo" else "+ Añadir nueva deuda"
        pintarSync()

        cuerpo.removeAllViews()
        resumen(d, primera)
        pestanas(d)
        when (tab) {
            0 -> {
                val l = d.deudasActivas().filter { enFiltro(d, it) }
                if (l.isEmpty()) vacio("No tienes deudas activas${deQuincena()}.\nUsa \"+ Añadir nueva deuda\" para registrar una.")
                secciones(d, l) { c, q -> tarjetaDeuda(d, c, q) }
            }
            1 -> {
                val l = d.fijos().filter { enFiltro(d, it) }
                if (l.isEmpty()) vacio("No tienes gastos fijos${deQuincena()}.\nUsa \"+ Añadir gasto fijo\" para registrar uno.")
                secciones(d, l) { c, q -> tarjetaFijo(d, c, q) }
            }
            2 -> totalMes(d)
            3 -> {
                val l = d.deudasPagadas().filter { enFiltro(d, it) }
                if (l.isEmpty()) vacio(if (quincena == 0) "Aquí aparecerán las deudas cuando termines de pagarlas." else "No hay deudas pagadas${deQuincena()}.")
                else cuerpo.addView(texto((if (l.size == 1) "1 deuda pagada" else "${l.size} deudas pagadas") + "  ·  total pagado: " + Fmt.money(l.sumOf { d.abonado(it) }), 13f, GRIS), lp(arriba = 12))
                l.forEach { cuerpo.addView(tarjetaPagada(d, it), lp(arriba = 10)) }
            }
            else -> listaAbonos(d)
        }
        scroll.post { scroll.scrollTo(0, y) }
    }

    /** Una tarjeta por quincena con deudas, gastos fijos y el total a pagar; al final, el del mes. */
    private fun totalMes(d: Datos) {
        fun linea(a: String, b: String, color: Int, tam: Float = 14f, negrita: Boolean = false) = fila().apply {
            addView(texto(a, tam, color, negrita), lp(peso = 1f)); addView(texto(b, tam, color, negrita), lp(JUSTO, izq = 8))
        }
        fun pie(t: LinearLayout, titulo: String, l: List<PagoMes>) {
            val total = l.sumOf { it.valor }; val pagado = l.filter { it.estado == 2 }.sumOf { it.valor }
            t.addView(fila().apply { addView(texto(titulo, 13f, TINTA, true), lp(peso = 1f)); addView(texto(Fmt.money(total), 20f, AZUL, true), lp(JUSTO, izq = 8)) }, lp(arriba = 8))
            if (total > 0 && pagado == total) t.addView(texto("✓ Todo pagado", 14f, VERDE, true), lp(arriba = 2))
            else t.addView(fila().apply {
                addView(texto("Ya pagado: " + Fmt.money(pagado), 13f, if (pagado > 0) VERDE else GRIS), lp(peso = 1f))
                addView(texto("Falta: " + Fmt.money(total - pagado), 13f, if (l.any { it.estado == 1 }) ROJO else TINTA, true), lp(JUSTO, izq = 8))
            }, lp(arriba = 2))
        }
        val todo = ArrayList<PagoMes>()
        for (q in 1..2) {
            if (quincena != 0 && q != quincena) continue
            val l = d.totalMes(q, Fmt.hoy()); todo.addAll(l)
            val t = tarjeta()
            t.addView(texto("Quincena ${if (q == 1) "15" else "30"}", 17f, TINTA, true))
            t.addView(texto("Se paga el " + Fmt.diaSemana(d.diaPago(q, Fmt.hoy().take(7))), 13f, GRIS))
            if (l.isEmpty()) t.addView(texto("No hay nada para pagar en esta quincena.", 14f, GRIS), lp(arriba = 8))
            for ((nombre, g) in listOf("DEUDAS" to l.filter { it.c.esDeuda }, "GASTOS FIJOS" to l.filter { !it.c.esDeuda })) {
                if (g.isEmpty()) continue
                t.addView(linea(nombre, Fmt.money(g.sumOf { it.valor }), AZUL, 12f, true), lp(arriba = 12))
                g.forEach { t.addView(linea((if (it.estado == 2) "✓ " else "") + it.c.nombre, Fmt.money(it.valor), if (it.estado == 2) VERDE else if (it.estado == 1) ROJO else TINTA), lp(arriba = 5)) }
            }
            t.addView(View(this).apply { setBackgroundColor(BORDE) }, lp(h = dp(1), arriba = 12))
            pie(t, "TOTAL A PAGAR", l)
            cuerpo.addView(t, lp(arriba = 12))
        }
        if (quincena == 0) cuerpo.addView(tarjeta().apply { background = forma(SUAVE, AZUL); setPadding(dp(14), dp(4), dp(14), dp(12)); pie(this, "TOTAL A PAGAR EN EL MES", todo) }, lp(arriba = 12))
    }

    private fun vacio(t: String) {
        cuerpo.addView(texto(t, 14f, GRIS).apply { gravity = Gravity.CENTER; setPadding(0, dp(40), 0, dp(40)) }, lp())
    }

    private fun resumen(d: Datos, primera: Boolean) {
        var q15 = 0L; var q30 = 0L
        val vig = d.vigentes()
        for (c in vig) { val (a, b) = d.pagoDelMes(c, Fmt.hoy()); q15 += a; q30 += b }
        val act = d.deudasActivas()
        fun queda(ing: Long, pagar: Long, fin: String): Pair<String, Int> {
            val r = ing - pagar
            return Pair((if (r >= 0) "Te queda " else "Te falta ") + Fmt.money(Math.abs(r)) + fin, if (r >= 0) VERDE else ROJO)
        }
        fun caja(titulo: String, valor: Long, linea: Pair<String, Int>, actual: Boolean, q: Int = -1) = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(12), dp(9), dp(8), dp(9))
            val marcada = if (quincena == 0) actual else q == quincena
            background = forma(if (quincena != 0 && marcada) SUAVE else Color.WHITE, if (marcada) AZUL else BORDE, 10, if (marcada) 2 else 1)
            if (q >= 0) setOnClickListener { filtrar(if (q == quincena) 0 else q) }
            addView(texto(titulo, 11f, if (actual) AZUL else GRIS, true).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END })
            addView(texto(Fmt.money(valor), 18f, TINTA, true).apply { maxLines = 1; setAutoSizeSafe(this) })
            addView(texto(linea.first, 11.5f, linea.second).apply { minLines = 1; maxLines = 2 })
        }
        val i15 = d.ingresoQ15; val i30 = d.ingresoQ30
        val sin = Pair("Ingreso sin definir", GRIS)
        fun par(a: View, b: View) = LinearLayout(this).apply {
            addView(a, lp(h = LLENO, peso = 1f)); addView(b, lp(h = LLENO, peso = 1f, izq = 10))
        }
        cuerpo.addView(par(
            caja("QUINCENA 15" + (if (primera) " · ACTUAL" else ""), q15, if (i15 > 0) queda(i15, q15, "") else sin, primera, 1),
            caja("QUINCENA 30" + (if (!primera) " · ACTUAL" else ""), q30, if (i30 > 0) queda(i30, q30, "") else sin, !primera, 2)), lp())
        cuerpo.addView(par(
            caja("TOTAL DEL MES", q15 + q30, if (i15 + i30 > 0) queda(i15 + i30, q15 + q30, "") else Pair("${vig.size} " + (if (vig.size == 1) "concepto activo" else "conceptos activos"), GRIS), false, 0),
            caja("DEUDA PENDIENTE", act.sumOf { d.saldo(it) }, Pair(if (act.isEmpty()) "Sin deudas activas" else "${act.size} " + (if (act.size == 1) "deuda" else "deudas"), GRIS), false)), lp(arriba = 10))
    }

    private fun setAutoSizeSafe(t: TextView) {
        if (android.os.Build.VERSION.SDK_INT >= 26) t.setAutoSizeTextTypeUniformWithConfiguration(11, 18, 1, android.util.TypedValue.COMPLEX_UNIT_SP)
    }

    private fun pestanas(d: Datos) {
        val nombres = listOf("Deudas activas (${d.deudasActivas().count { enFiltro(d, it) }})", "Gastos fijos (${d.fijos().count { enFiltro(d, it) }})",
            "Total mes", "Deudas pagadas (${d.deudasPagadas().count { enFiltro(d, it) }})", "Abonos (${abonosVisibles(d).size})")
        cuerpo.addView(fila().apply {
            listOf("Todo el mes", "Quincena 15", "Quincena 30").forEachIndexed { i, n ->
                addView(boton(n, i == quincena) { filtrar(i) }.apply { textSize = 13f; setPadding(dp(4), dp(6), dp(4), dp(6)); minHeight = dp(40) }, lp(peso = 1f, izq = if (i == 0) 0 else 8))
            }
        }, lp(arriba = 12))
        val f = fila()
        val hs = HorizontalScrollView(this).apply { isHorizontalScrollBarEnabled = false; addView(f) }
        nombres.forEachIndexed { i, n ->
            f.addView(texto(n, 14f, if (i == tab) Color.WHITE else GRIS, i == tab).apply {
                gravity = Gravity.CENTER; minHeight = dp(40)
                setPadding(dp(13), dp(6), dp(13), dp(6))
                background = if (i == tab) forma(AZUL, AZUL, 20) else forma(Color.WHITE, BORDE, 20)
                setOnClickListener { irA(i) }
                if (i == tab) post { hs.scrollTo(maxOf(0, left - dp(40)), 0) }
            }, lp(JUSTO, izq = if (i == 0) 0 else 8))
        }
        cuerpo.addView(hs, lp(arriba = 10))
    }

    private fun tarjetaDeuda(d: Datos, c: Concepto, q: Int): View {
        val ab = d.abonado(c); val saldo = d.saldo(c); val mes = c.q15 + c.q30
        val pago = d.pago(c, q, Fmt.hoy())
        val t = tarjetaPago(pago)
        avisoPago(pago, true)?.let { t.addView(it, lp()) }
        t.addView(fila().apply {
            addView(texto(c.nombre, 17f, TINTA, true), lp(peso = 1f))
            addView(columna(texto("Saldo pendiente", 11f, GRIS).apply { gravity = Gravity.END }, texto(Fmt.money(saldo), 18f, TINTA, true).apply { gravity = Gravity.END }), lp(JUSTO, izq = 8))
        })
        val p = if (c.inicial > 0) minOf(1000L, ab * 1000 / c.inicial).toInt() else 0
        val barra = LinearLayout(this).apply { background = forma(Color.rgb(230, 234, 241), Color.rgb(230, 234, 241), 4) }
        if (p > 0) barra.addView(View(this).apply { background = forma(VERDE, VERDE, 4) }, LinearLayout.LayoutParams(0, LLENO, p.toFloat()))
        barra.addView(View(this), LinearLayout.LayoutParams(0, LLENO, 1000f - p))
        t.addView(barra, lp(h = dp(8), arriba = 8))
        t.addView(texto("Abonado ${Fmt.money(ab)} de ${Fmt.money(c.inicial)} · ${p / 10} %", 13f), lp(arriba = 6))
        if (c.unico) {
            val dias = Fmt.diasPara(c.vence)
            t.addView(texto("Pago único el ${Fmt.fecha(c.vence)} · ${Fmt.textoVence(c.vence)}", 13f, if (dias < 0) ROJO else if (dias <= 7) NARANJA else GRIS, dias <= 7), lp(arriba = 2))
        } else {
            val partes = ArrayList<String>()
            if (c.q15 > 0) partes.add("quincena 15: " + Fmt.money(c.q15))
            if (c.q30 > 0) partes.add("quincena 30: " + Fmt.money(c.q30))
            val meses = if (mes > 0) (saldo + mes - 1) / mes else 0
            t.addView(texto(if (mes == 0L) "Sin cuota definida" else "Cuota " + partes.joinToString(" · ") + " · " + (if (meses == 1L) "falta 1 mes" else "faltan $meses meses"), 13f, GRIS), lp(arriba = 2))
        }
        t.addView(fila().apply {
            addView(boton("Abonar", true) { dialogoAbono(c.id, q) }, lp(peso = 1f))
            addView(boton("Ver abonos") {
                if (d.abonosDe(c).any { !enFiltro(d, it, c) }) quincena = 0   // que no falte ninguno
                filtro = c.id; irA(4)
            }, lp(JUSTO, izq = 8))
            addView(boton("Editar") { dialogoConcepto(c.id, true) }, lp(JUSTO, izq = 8))
        }, lp(arriba = 10))
        return t
    }

    private fun tarjetaFijo(d: Datos, c: Concepto, q: Int): View {
        val pago = d.pago(c, q, Fmt.hoy())
        val t = tarjetaPago(pago)
        avisoPago(pago, false)?.let { t.addView(it, lp()) }
        t.addView(fila().apply {
            addView(columna(texto(c.nombre, 17f, TINTA, true), texto("Quincena 15: ${Fmt.money(c.q15)}\nQuincena 30: ${Fmt.money(c.q30)}", 13f, GRIS)), lp(peso = 1f))
            addView(columna(texto("Total al mes", 11f, GRIS).apply { gravity = Gravity.END }, texto(Fmt.money(c.q15 + c.q30), 17f, TINTA, true).apply { gravity = Gravity.END }), lp(JUSTO, izq = 8))
        })
        t.addView(fila().apply {
            val si = pago.estado == 2
            addView(boton(if (si) "✓  Pagado" else "☐  Ya pagué", si) { marcarPago(c.id, q) }.apply { if (si) background = forma(VERDE, VERDE, 8) }, lp(peso = 1f))
            addView(boton("Editar") { dialogoConcepto(c.id, false) }, lp(JUSTO, izq = 8))
        }, lp(arriba = 10))
        return t
    }

    private fun filaAbono(a: Abono, titulo: String): View = fila().apply {
        setPadding(0, dp(7), 0, dp(7))
        addView(columna(texto(titulo, 14f, TINTA, true), texto(listOf(Fmt.fecha(a.fecha), a.tipo, a.nota).filter { it.isNotEmpty() }.joinToString(" · "), 12.5f, GRIS)), lp(peso = 1f))
        addView(texto(Fmt.money(a.valor), 15f, TINTA, true), lp(JUSTO, izq = 8))
    }

    private fun tarjetaPagada(d: Datos, c: Concepto): View {
        val t = tarjeta()
        val ab = d.abonosDe(c)
        t.addView(fila().apply {
            addView(columna(texto(c.nombre, 17f, TINTA, true), texto("Pagada el ${Fmt.fecha(d.fechaPago(c))}", 13f, VERDE)), lp(peso = 1f))
            addView(texto(Fmt.money(d.abonado(c)), 17f, TINTA, true), lp(JUSTO, izq = 8))
        })
        val ver = abierta == c.id
        if (ver) {
            ab.forEach { t.addView(filaAbono(it, it.tipo.ifEmpty { "Abono" }), lp()) }
            t.addView(boton("Eliminar del histórico", color = ROJO) {
                confirmar("Eliminar del histórico", "¿Eliminar \"${c.nombre}\" y sus ${ab.size} abonos (${Fmt.money(d.abonado(c))})?\n\nSe borra en todos tus equipos y no se puede deshacer.", "Eliminar") {
                    guardar { Store.borrarConcepto(it, c.id) }
                }
            }, lp(arriba = 8))
        } else t.addView(texto(if (ab.size == 1) "Ver su abono" else "Ver sus ${ab.size} abonos", 13f, AZUL, true), lp(arriba = 4))
        t.setOnClickListener { abierta = if (ver) 0 else c.id; pintar() }
        return t
    }

    private fun listaAbonos(d: Datos) {
        val deudas = d.conceptos.filter { it.esDeuda }.sortedBy { it.nombre }
        if (deudas.none { it.id == filtro }) filtro = 0
        val sel = deudas.firstOrNull { it.id == filtro }
        cuerpo.addView(boton("Mostrar: " + (sel?.nombre ?: "todas las deudas") + "  ▾") {
            val op = listOf("Todas las deudas") + deudas.map { it.nombre + (if (d.pagada(it)) " (pagada)" else "") }
            AlertDialog.Builder(this).setItems(op.toTypedArray()) { _, i -> filtro = if (i == 0) 0 else deudas[i - 1].id; pintar() }.show()
        }, lp(arriba = 12))
        val l = abonosVisibles(d).filter { filtro == 0 || it.conceptoId == filtro }.sortedWith(Datos.POR_FECHA)
        cuerpo.addView(texto(if (l.isEmpty()) "Sin abonos registrados${deQuincena()}" else (if (l.size == 1) "1 abono" else "${l.size} abonos") + "  ·  total: " + Fmt.money(l.sumOf { it.valor }), 13f, GRIS), lp(arriba = 10))
        for (a in l) {
            val c = d.conceptos.firstOrNull { it.id == a.conceptoId }
            val t = tarjeta().apply { setPadding(dp(14), dp(5), dp(14), dp(5)) }
            t.addView(filaAbono(a, c?.nombre ?: "(eliminada)"))
            t.setOnClickListener {
                confirmar("Eliminar abono", "${c?.nombre ?: ""} · ${Fmt.fecha(a.fecha)} · ${Fmt.money(a.valor)}\n\n¿Eliminar este abono? El saldo de la deuda volverá a subir." +
                    (if (c != null && Store.d.pagada(c)) " La deuda saldrá del histórico y quedará activa otra vez." else ""), "Eliminar") { guardar { Store.borrarAbono(it, a.id) } }
            }
            cuerpo.addView(t, lp(arriba = 8))
        }
        if (l.isNotEmpty()) cuerpo.addView(texto("Toca un abono para eliminarlo.", 12f, GRIS), lp(arriba = 8))
    }

    // ------------------------------------------------------------ diálogos

    private fun hoja(titulo: String, contenido: (Dialog, LinearLayout) -> Unit): Dialog {
        val dlg = Dialog(this)
        dlg.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE)
        val v = columna().apply { setPadding(dp(18), dp(18), dp(18), dp(18)) }
        v.addView(texto(titulo, 18f, TINTA, true), lp())
        contenido(dlg, v)
        dlg.setContentView(ScrollView(this).apply { addView(v) })
        dlg.window?.apply {
            setBackgroundDrawable(android.graphics.drawable.InsetDrawable(forma(FONDO, FONDO, 14), dp(12)))
            setLayout(LLENO, JUSTO)
            setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
        }
        dlg.show()
        return dlg
    }

    private fun campo(nombre: String, valor: String = "", max: Int = 60) = EditText(this).apply {
        setText(valor); textSize = 16f; setTextColor(TINTA)
        contentDescription = nombre
        background = forma(Color.WHITE, Color.rgb(200, 207, 218), 8)
        setPadding(dp(12), dp(10), dp(12), dp(10))
        isSingleLine = true
        inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
        filters = arrayOf(InputFilter.LengthFilter(max))
    }

    private fun campoDinero(nombre: String, valor: Long = 0, alCambiar: () -> Unit = {}) = campo(nombre, if (valor > 0) Fmt.miles(valor) else "", 18).apply {
        inputType = InputType.TYPE_CLASS_NUMBER
        keyListener = android.text.method.DigitsKeyListener.getInstance("0123456789.")
        addTextChangedListener(object : TextWatcher {
            var ocupado = false
            override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun afterTextChanged(e: Editable) {
                if (ocupado) return
                ocupado = true
                val v = dinero(this@apply)
                val f = if (v == 0L) "" else Fmt.miles(v)
                if (f != e.toString()) {
                    val desdeFin = e.length - selectionStart
                    setText(f)
                    setSelection((f.length - desdeFin).coerceIn(0, f.length))
                }
                ocupado = false
                alCambiar()
            }
        })
    }

    private fun dinero(e: EditText): Long = e.text.filter { it in '0'..'9' }.take(13).toString().ifEmpty { "0" }.toLong()

    private fun etiqueta(t: String) = texto(t, 12.5f, GRIS)

    /** Tarjeta que se marca como opción; devuelve cómo pintarla. */
    private inner class Opcion(val titulo: String, sub: String, val valor: Long = -1, compacta: Boolean = false) {
        private val punto = texto("○", 18f, GRIS)
        val vista = LinearLayout(this@MainActivity).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(12), dp(9), dp(12), dp(9))
            minimumHeight = dp(if (compacta) 48 else 56)
            addView(punto, lp(JUSTO))
            addView(columna(texto(titulo, 15f, TINTA, true), texto(sub, 12f, GRIS)), lp(peso = 1f, izq = 10))
            if (valor >= 0) addView(texto(Fmt.money(valor), 16f, TINTA, true), lp(JUSTO, izq = 8))
        }

        fun marcar(si: Boolean) {
            punto.text = if (si) "◉" else "○"
            punto.setTextColor(if (si) AZUL else GRIS)
            vista.background = if (si) forma(SUAVE, AZUL, 8, 2) else forma(Color.WHITE, BORDE, 8)
            vista.isSelected = si
        }
    }

    private fun selectorFecha(inicial: String, max: Long? = null, alCambiar: (String) -> Unit): TextView {
        var iso = inicial
        lateinit var b: TextView
        b = boton(Fmt.fecha(iso) + "  ▾") {
            val c = Fmt.cal(iso)
            val dp = DatePickerDialog(this, { _, a, m, d ->
                iso = String.format(Locale.US, "%04d-%02d-%02d", a, m + 1, d)
                b.text = Fmt.fecha(iso) + "  ▾"
                alCambiar(iso)
            }, c.get(Calendar.YEAR), c.get(Calendar.MONTH), c.get(Calendar.DAY_OF_MONTH))
            if (max != null) dp.datePicker.maxDate = max
            dp.show()
        }
        return b
    }

    private fun dialogoAbono(id: Int, quincenaDe: Int) {
        val c = Store.d.conceptos.firstOrNull { it.id == id } ?: return
        val saldo = Store.d.saldo(c)
        hoja("Registrar abono") { dlg, v ->
            v.addView(texto(c.nombre, 16f, TINTA, true), lp(arriba = 8))
            v.addView(texto("Saldo pendiente: ${Fmt.money(saldo)}" + (if (c.unico) " · fecha de pago: ${Fmt.fecha(c.vence)}" else ""), 13f, GRIS), lp())

            val ops = ArrayList<Pair<Opcion, String>>()
            ops.add(Pair(Opcion("Pago total", "La deuda pasa al histórico", saldo), "Pago total"))
            fun cuota(q: Long, n: String) {
                if (q > 0) ops.add(Pair(Opcion("Cuota fija · quincena $n", if (q > saldo) "Tu cuota es ${Fmt.money(q)}, pero debes menos" else "La cuota que tienes definida", minOf(q, saldo)), "Cuota quincena $n"))
            }
            cuota(c.q15, "15"); cuota(c.q30, "30")
            val otra = Opcion("Otro valor", "Escribe cuánto vas a pagar")
            ops.add(Pair(otra, "Otro valor"))
            var sel = ops[0].first
            var fecha = Fmt.hoy()
            val previo = texto("", 13f)
            lateinit var otro: EditText
            fun valor() = if (sel == otra) dinero(otro) else sel.valor
            fun ver() {
                ops.forEach { it.first.marcar(it.first == sel) }
                otro.visibility = if (sel == otra) View.VISIBLE else View.GONE
                val x = valor()
                previo.setTextColor(if (x > saldo) ROJO else if (x == saldo) VERDE else GRIS)
                previo.text = when {
                    x <= 0 -> "Escribe el valor del abono."
                    x > saldo -> "El valor supera lo que debes (${Fmt.money(saldo)})."
                    x == saldo -> "Con este abono la deuda queda pagada."
                    else -> "Saldo después del abono: ${Fmt.money(saldo - x)}"
                }
            }
            otro = campoDinero("Valor del abono") { ver() }
            ops.forEach { (o, _) ->
                v.addView(o.vista, lp(arriba = 8))
                o.vista.setOnClickListener { sel = o; ver(); if (o == otra) otro.requestFocus() }
            }
            v.addView(otro, lp(arriba = 8))
            v.addView(etiqueta("Fecha del pago"), lp(arriba = 12))
            v.addView(selectorFecha(fecha, System.currentTimeMillis()) { fecha = it }, lp(arriba = 4))
            v.addView(etiqueta("Nota (opcional)"), lp(arriba = 10))
            val nota = campo("Nota", max = 120)
            v.addView(nota, lp(arriba = 4))
            v.addView(previo, lp(arriba = 12))
            v.addView(fila().apply {
                addView(boton("Cancelar") { dlg.dismiss() }, lp(peso = 1f))
                addView(boton("Guardar abono", true) {
                    val x = valor()
                    // el saldo pudo cambiar desde otro equipo mientras el diálogo estaba abierto
                    val ahora = Store.d.conceptos.firstOrNull { it.id == id }?.let { Store.d.saldo(it) } ?: 0L
                    if (x in 1..saldo && x > ahora) {
                        dlg.dismiss()
                        aviso("La deuda cambió", "Desde otro equipo se registró un cambio y ahora debes ${Fmt.money(ahora)}. Revisa y vuelve a abonar.")
                    } else if (x in 1..saldo) {
                        val tipo = if (x == ahora) "Pago total" else ops.first { it.first == sel }.second
                        val t = System.currentTimeMillis()
                        if (guardar { it.abonos.add(Abono(Store.nuevoId(it), id, fecha, x, tipo, nota.text.toString().trim(), t, t)) }) {
                            dlg.dismiss()
                            if (x == ahora) aviso("Deuda pagada", "¡Terminaste de pagar \"${c.nombre}\"! La deuda pasó al histórico.")
                        }
                    }
                }, lp(peso = 1.4f, izq = 8))
            }, lp(arriba = 14))
            val primera = Calendar.getInstance().get(Calendar.DAY_OF_MONTH) <= 15
            if (!c.unico) {
                val q15 = ops.firstOrNull { it.second == "Cuota quincena 15" }
                val q30 = ops.firstOrNull { it.second == "Cuota quincena 30" }
                sel = ((if (if (quincenaDe == 0) primera else quincenaDe == 1) q15 ?: q30 else q30 ?: q15) ?: ops.last()).first
            }
            ver()
        }
    }

    private fun dialogoConcepto(id: Int?, deudaInicial: Boolean) {
        val ex = if (id == null) null else Store.d.conceptos.firstOrNull { it.id == id } ?: return
        val abonado = if (ex == null) 0L else Store.d.abonado(ex)
        var esDeuda = ex?.esDeuda ?: deudaInicial
        var unico = ex?.unico ?: false
        var vence = if (ex != null && ex.unico) ex.vence else Fmt.iso(Calendar.getInstance().apply { add(Calendar.MONTH, 1) })
        hoja(if (ex == null) "Añadir nueva deuda o gasto" else if (esDeuda) "Editar deuda" else "Editar gasto fijo") { dlg, v ->
            val oCuotas = Opcion("Deuda a cuotas", "La pagas por quincena", compacta = true)
            val oUnico = Opcion("Pago único", "Todo en una fecha", compacta = true)
            val oFijo = Opcion("Gasto fijo", "Todos los meses", compacta = true)
            val nombre = campo("Nombre", ex?.nombre ?: "")
            val info = texto("", 13f, GRIS)
            lateinit var total: EditText; lateinit var q15: EditText; lateinit var q30: EditText
            fun actualizar() {
                if (unico) {
                    val t = Fmt.textoVence(vence).replaceFirstChar { it.uppercase() }
                    info.text = if (Fmt.diasPara(vence) < 0) "$t: quedará marcada como vencida"
                        else "$t · se suma a la quincena " + (if (vence.substring(8).toInt() <= 15) "15" else "30") + " de " + Fmt.mes(vence)
                    return
                }
                val mes = dinero(q15) + dinero(q30)
                var s = "Total al mes: " + Fmt.money(mes)
                if (esDeuda && mes > 0 && dinero(total) > abonado) {
                    val m = (dinero(total) - abonado + mes - 1) / mes
                    s += " · terminarías de pagar en " + (if (m == 1L) "1 mes" else "$m meses")
                }
                info.text = s
            }
            total = campoDinero("Valor total", ex?.inicial ?: 0) { actualizar() }
            q15 = campoDinero("Cuota quincena 15", ex?.q15 ?: 0) { actualizar() }
            q30 = campoDinero("Cuota quincena 30", ex?.q30 ?: 0) { actualizar() }
            val gTotal = columna().apply {
                addView(etiqueta(if (ex == null) "Valor total de la deuda (lo que debes hoy)" else "Valor total de la deuda" + (if (abonado > 0) " · ya abonado: ${Fmt.money(abonado)}" else "")))
                addView(total, lp(arriba = 4))
            }
            val gCuotas = fila().apply {
                addView(columna().apply { addView(etiqueta("Cuota quincena 15")); addView(q15, lp(arriba = 4)) }, lp(peso = 1f))
                addView(columna().apply { addView(etiqueta("Cuota quincena 30")); addView(q30, lp(arriba = 4)) }, lp(peso = 1f, izq = 10))
            }
            val gVence = columna().apply {
                addView(etiqueta("Fecha en que la pagas completa"))
                addView(selectorFecha(vence) { vence = it; actualizar() }, lp(arriba = 4))
            }
            fun tipo(d: Boolean, u: Boolean) {
                esDeuda = d; unico = d && u
                oCuotas.marcar(d && !u); oUnico.marcar(unico); oFijo.marcar(!d)
                gTotal.visibility = if (d) View.VISIBLE else View.GONE
                gCuotas.visibility = if (unico) View.GONE else View.VISIBLE
                gVence.visibility = if (unico) View.VISIBLE else View.GONE
                actualizar()
            }
            if (ex == null || ex.esDeuda) {
                v.addView(oCuotas.vista, lp(arriba = 12)); v.addView(oUnico.vista, lp(arriba = 6))
                if (ex == null) v.addView(oFijo.vista, lp(arriba = 6))
            }
            oCuotas.vista.setOnClickListener { tipo(true, false) }
            oUnico.vista.setOnClickListener { tipo(true, true) }
            oFijo.vista.setOnClickListener { tipo(false, false) }
            v.addView(etiqueta("Nombre"), lp(arriba = 12)); v.addView(nombre, lp(arriba = 4))
            v.addView(gTotal, lp(arriba = 10)); v.addView(gCuotas, lp(arriba = 10)); v.addView(gVence, lp(arriba = 10))
            v.addView(info, lp(arriba = 8))
            val nota = campo("Nota", ex?.nota ?: "", 120)
            v.addView(etiqueta("Nota (opcional)"), lp(arriba = 10)); v.addView(nota, lp(arriba = 4))

            v.addView(fila().apply {
                addView(boton("Cancelar") { dlg.dismiss() }, lp(peso = 1f))
                addView(boton(if (ex == null) "Añadir" else "Guardar cambios", true) {
                    val n = nombre.text.toString().trim()
                    val falta = when {
                        n.isEmpty() -> "Escribe un nombre."
                        esDeuda && dinero(total) <= 0 -> "Escribe el valor total de la deuda."
                        esDeuda && dinero(total) < abonado -> "El valor total no puede ser menor que lo ya abonado (${Fmt.money(abonado)})."
                        !esDeuda && dinero(q15) + dinero(q30) <= 0 -> "Escribe cuánto pagas en al menos una quincena."
                        Store.d.vigentes().any { it.id != id && it.nombre.equals(n, true) } -> "Ya tienes un concepto activo llamado \"$n\"."
                        ex != null && Store.d.conceptos.none { it.id == id } -> "Se eliminó desde otro equipo."
                        else -> null
                    }
                    var nuevo = 0
                    if (falta != null) aviso("Revisa los datos", falta)
                    else if (guardar { d ->
                            val t = System.currentTimeMillis()
                            val c = if (ex == null) Concepto(id = Store.nuevoId(d), esDeuda = esDeuda, creada = Fmt.hoy(), alta = t).also { d.conceptos.add(it); nuevo = it.id }
                                else d.conceptos.first { it.id == id }
                            // una cuota recién puesta empieza a contar desde hoy
                            if (ex != null && !unico && (c.q15 == 0L && dinero(q15) > 0 || c.q30 == 0L && dinero(q30) > 0)) c.creada = Fmt.hoy()
                            c.nombre = n
                            c.inicial = if (esDeuda) dinero(total) else 0
                            c.q15 = if (unico) 0 else dinero(q15)
                            c.q30 = if (unico) 0 else dinero(q30)
                            c.vence = if (unico) vence else ""
                            c.nota = nota.text.toString().trim()
                            c.mod = maxOf(t, c.mod + 1)
                        }) {
                        dlg.dismiss()
                        if (ex == null) {
                            if (Store.d.conceptos.any { it.id == nuevo && !enFiltro(Store.d, it) }) quincena = 0   // que se vea lo recién añadido
                            irA(if (esDeuda) 0 else 1)
                        }
                    }
                }, lp(peso = 1.4f, izq = 8))
            }, lp(arriba = 16))
            if (ex != null) v.addView(boton("Eliminar", color = ROJO) {
                val n = Store.d.abonosDe(ex).size
                confirmar("Eliminar", "¿Eliminar \"${ex.nombre}\"?" + (if (n > 0 && ex.esDeuda) "\n\nTambién se borrarán sus $n abonos (${Fmt.money(abonado)})." else "") +
                    "\n\nSe borra en todos tus equipos y no se puede deshacer.", "Eliminar") { if (guardar { Store.borrarConcepto(it, ex.id) }) dlg.dismiss() }
            }, lp(arriba = 8))
            tipo(esDeuda, unico)
        }
    }

    private fun dialogoIngresos() {
        hoja("Lo que recibes cada quincena") { dlg, v ->
            v.addView(texto("Sirve para calcular cuánto te queda después de pagar.", 13f, GRIS), lp(arriba = 4))
            val a = campoDinero("Ingreso quincena 15", Store.d.ingresoQ15)
            val b = campoDinero("Ingreso quincena 30", Store.d.ingresoQ30)
            v.addView(etiqueta("Quincena 15"), lp(arriba = 12)); v.addView(a, lp(arriba = 4))
            v.addView(etiqueta("Quincena 30"), lp(arriba = 10)); v.addView(b, lp(arriba = 4))
            v.addView(fila().apply {
                addView(boton("Cancelar") { dlg.dismiss() }, lp(peso = 1f))
                addView(boton("Guardar", true) {
                    if (guardar { it.ingresoQ15 = dinero(a); it.ingresoQ30 = dinero(b); it.ingresoMod = maxOf(System.currentTimeMillis(), it.ingresoMod + 1) }) dlg.dismiss()
                }, lp(peso = 1f, izq = 8))
            }, lp(arriba = 16))
        }
    }

    private fun abrirWeb(url: String) {
        try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) } catch (e: Exception) { aviso("No se pudo abrir", url) }
    }

    private fun dialogoSync() {
        if (Sync.token != null) {
            hoja("Este celular está conectado") { dlg, v ->
                v.addView(texto("Todas las apps que tengan el mismo token ven los mismos datos.", 14f), lp(arriba = 8))
                var s = if (Sync.login != null) "Repositorio: ${Sync.login}/${Sync.REPO}\n" else ""
                if (Sync.ultima > 0) s += "Última sincronización: " + SimpleDateFormat("dd/MM/yyyy HH:mm:ss", Locale.US).format(Date(Sync.ultima)) + "\n"
                v.addView(texto(s + Sync.mensaje, 13f, if (Sync.estado == Sync.Estado.ERROR) ROJO else GRIS), lp(arriba = 10))
                v.addView(fila().apply {
                    addView(boton("Desconectar", color = ROJO) {
                        confirmar("Desconectar", "¿Dejar de sincronizar este celular?\n\nTus datos se quedan aquí, pero los cambios ya no pasarán al PC ni al revés.", "Desconectar") {
                            dlg.dismiss()
                            Thread { Sync.desconectar(applicationContext) }.start()
                        }
                    }, lp(peso = 1f))
                    addView(boton("Cerrar", true) { dlg.dismiss() }, lp(peso = 1f, izq = 8))
                }, lp(arriba = 14))
            }
            return
        }
        hoja("Unir este celular con tu PC") { dlg, v ->
            v.addView(texto("Pega aquí el mismo token que pusiste en el PC. En el programa de Windows lo encuentras en Sincronizar → Copiar token.", 14f), lp(arriba = 8))
            val t = campo("Token", max = 255).apply { inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD }
            v.addView(t, lp(arriba = 12))
            v.addView(boton("Pegar") {
                val cb = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                t.setText(cb.primaryClip?.getItemAt(0)?.coerceToText(this)?.toString()?.trim() ?: "")
            }, lp(arriba = 8))
            val estado = texto("Trata el token como una contraseña: quien lo tenga puede ver tus gastos.", 13f, GRIS)
            v.addView(estado, lp(arriba = 10))
            v.addView(texto("¿Aún no tienes token? Créalo en GitHub", 13f, AZUL, true).apply {
                setPadding(0, dp(10), 0, dp(10))
                setOnClickListener { abrirWeb("https://github.com/settings/personal-access-tokens/new?name=Control+de+gastos&contents=write") }
            }, lp())
            lateinit var conectar: TextView
            conectar = boton("Conectar", true) {
                val k = t.text.toString().trim()
                if (k.isEmpty() || k.any { it <= ' ' || it > '~' }) {
                    estado.setTextColor(ROJO); estado.text = "Pega el token completo, sin espacios."
                } else {
                    conectar.isEnabled = false
                    estado.setTextColor(GRIS); estado.text = "Comprobando con GitHub…"
                    Thread {
                        val err = try {
                            Sync.conectar(applicationContext, k); null
                        } catch (e: SyncException) {
                            e.message
                        } catch (e: java.io.IOException) {
                            "No se pudo llegar a GitHub. Revisa tu conexión a internet."
                        } catch (e: Exception) {
                            e.message ?: e.toString()
                        }
                        runOnUiThread {
                            conectar.isEnabled = true
                            if (err == null) { if (!isFinishing && dlg.isShowing) dlg.dismiss(); pintarSync() }
                            else { estado.setTextColor(ROJO); estado.text = err }
                        }
                    }.start()
                }
            }
            v.addView(fila().apply {
                addView(boton("Cancelar") { dlg.dismiss() }, lp(peso = 1f))
                addView(conectar, lp(peso = 1.4f, izq = 8))
            }, lp(arriba = 6))
        }
    }
}
