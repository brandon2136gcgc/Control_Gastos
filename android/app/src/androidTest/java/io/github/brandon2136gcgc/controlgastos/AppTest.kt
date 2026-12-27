package io.github.brandon2136gcgc.controlgastos

import android.content.Intent
import android.util.Base64
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket

/** GitHub simulado: /user, /repos/x/y y contents con sha, ETag, 304 y 409. */
class Falso(@Volatile var contenido: String?) {
    private val s = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
    val url = "http://127.0.0.1:${s.localPort}"
    private var n = 0
    @Volatile var sha = "s0"
    init { Thread { while (true) { val c = s.accept(); Thread { try { c.use { uno(it) } } catch (e: Exception) { } }.start() } }.start() }

    @Synchronized fun poner(json: String) { contenido = Base64.encodeToString(json.toByteArray(), Base64.DEFAULT); sha = "s${++n}" }
    fun datos() = Datos.deTexto(String(Base64.decode(contenido, Base64.DEFAULT)))

    private fun uno(c: Socket) {
        val e = c.getInputStream()
        val h = StringBuilder()
        while (!h.endsWith("\r\n\r\n")) { val b = e.read(); if (b < 0) return; h.append(b.toChar()) }
        val largo = Regex("(?i)content-length: (\\d+)").find(h)?.groupValues?.get(1)?.toInt() ?: 0
        val buf = ByteArray(largo); var o = 0
        while (o < largo) { val r = e.read(buf, o, largo - o); if (r < 0) break; o += r }
        var cod = 404; var resp = "{}"
        synchronized(this) {
            when {
                !h.contains("Bearer token-de-prueba") -> cod = 401
                h.startsWith("GET /user ") -> { cod = 200; resp = "{\"login\":\"pepe\"}" }
                h.startsWith("GET /repos/pepe/Control_Gastos_Datos ") -> { cod = 200; resp = "{\"private\":true}" }
                h.startsWith("GET /repos/pepe/Control_Gastos_Datos/contents/datos.json") ->
                    if (h.contains("\"$sha\"")) { cod = 304; resp = "" }
                    else { cod = 200; resp = JSONObject().put("sha", sha).put("content", contenido).toString() }
                h.startsWith("PUT ") -> {
                    val j = JSONObject(String(buf))
                    if (j.optString("sha") != sha) cod = 409
                    else { contenido = j.getString("content"); sha = "s${++n}"; cod = 200; resp = "{\"content\":{\"sha\":\"$sha\"}}" }
                }
            }
        }
        val b = resp.toByteArray()
        c.getOutputStream().apply {
            write("HTTP/1.1 $cod X\r\nContent-Type: application/json\r\nETag: \"$sha\"\r\nContent-Length: ${b.size}\r\nConnection: close\r\n\r\n".toByteArray())
            write(b); flush()
        }
    }
}

@RunWith(AndroidJUnit4::class)
class AppTest {
    private val ins = InstrumentationRegistry.getInstrumentation()
    private val dev = UiDevice.getInstance(ins)
    private val ctx = ins.targetContext

    private fun foto(n: String) { Thread.sleep(700); dev.takeScreenshot(File(ctx.filesDir, "$n.png")) }
    private fun ver(t: String, ms: Long = 8000) = assertNotNull("no aparece: $t", dev.wait(Until.findObject(By.textContains(t)), ms))
    private fun tocar(t: String) {
        val o = dev.wait(Until.findObject(By.text(t)), 8000)
        assertNotNull("no aparece el botón: $t", o)
        o.click(); Thread.sleep(400)
    }
    private fun escribir(campo: String, v: String) {
        val o = dev.wait(Until.findObject(By.desc(campo)), 5000)
        assertNotNull("no aparece el campo: $campo", o)
        o.text = v
    }
    private fun esperar(que: String, seg: Int = 15, c: () -> Boolean) {
        val fin = System.currentTimeMillis() + seg * 1000
        while (System.currentTimeMillis() < fin) { if (c()) return; Thread.sleep(200) }
        assertTrue(que, false)
    }

    @Test fun todo() {
        // datos de ejemplo escritos por el .exe
        val gh = Falso(null)
        gh.poner(String(ins.context.assets.open("remoto.json").readBytes()))
        val antes = gh.datos()
        Sync.api = gh.url
        ctx.startActivity(ctx.packageManager.getLaunchIntentForPackage(ctx.packageName)!!.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        ver("Versión " + BuildConfig.VERSION_NAME); ver("No tienes deudas activas"); foto("1-en-blanco")

        tocar("Sincronizar"); escribir("Token", "token-malo"); dev.pressBack()
        if (dev.findObject(By.text("Conectar")) == null) tocar("Sincronizar")
        escribir("Token", "token-malo"); tocar("Conectar"); ver("GitHub no acepta el token"); foto("2-token-malo")
        escribir("Token", "token-de-prueba"); tocar("Conectar")
        ver("Sincronizado", 15000)
        esperar("llegan los datos del PC") { Store.d.canon() == antes.canon() }
        ver("Bicicleta"); foto("3-sincronizado")

        // filtro por quincena
        ver("QUINCENA 15 ·"); tocar("Quincena 15"); ver("Deudas activas (1)"); assertTrue("Mateo es del 30", dev.findObject(By.text("Prestamo a Mateo")) == null); foto("3a-quincena-15")
        tocar("Quincena 30"); ver("Prestamo a Mateo"); ver("Deudas activas (2)"); foto("3b-quincena-30")
        tocar("Todo el mes")

        // un abono desde el celular llega al repositorio
        tocar("Abonar"); foto("4-abono"); tocar("Guardar abono")
        esperar("el abono llega a GitHub") { gh.datos().abonos.size == antes.abonos.size + 1 }

        ver("✓ Pagada"); foto("4a-abonada")

        // check de un gasto fijo: rojo, verde, otra vez rojo y verde
        val base = gh.datos().abonos.size
        dev.findObject(By.textStartsWith("Gastos fijos"))!!.click(); ver("Pendiente desde"); foto("4b-fijo-rojo")
        tocar("☐  Ya pagué"); ver("✓  Pagado"); esperar("el check llega a GitHub") { gh.datos().abonos.size == base + 1 }; foto("4c-fijo-verde")
        tocar("✓  Pagado"); esperar("quitar el check llega a GitHub") { gh.datos().abonos.size == base }
        tocar("☐  Ya pagué"); esperar("el check vuelve") { gh.datos().abonos.size == base + 1 }
        tocar("Total mes"); ver("TOTAL A PAGAR"); ver("GASTOS FIJOS"); foto("4d-total-mes")
        tocar("Quincena 15"); Thread.sleep(400); assertTrue("solo la del 15", dev.findObject(By.textStartsWith("TOTAL A PAGAR EN EL MES")) == null); foto("4e-total-15"); tocar("Todo el mes")
        dev.findObject(By.textStartsWith("Gastos fijos"))!!.click(); Thread.sleep(400)   // la fila de pestañas se desplaza: se vuelve de una en una
        dev.findObject(By.textStartsWith("Deudas activas"))!!.click(); Thread.sleep(400)

        // un cambio del PC aparece en el celular
        val pc = gh.datos()
        pc.conceptos.add(Concepto(id = 1999999, nombre = "Agregada en el PC", esDeuda = true, inicial = 80000, q15 = 20000, creada = "2026-12-27", alta = 5000000000000, mod = 5000000000000))
        gh.poner(pc.aTexto())
        esperar("el cambio del PC llega al celular") { Store.d.conceptos.any { it.nombre == "Agregada en el PC" } }

        // pago único nuevo
        tocar("+ Añadir nueva deuda"); tocar("Pago único"); escribir("Nombre", "Prestamo del celular"); escribir("Valor total", "1000000"); foto("5-pago-unico")
        dev.waitForIdle()
        if (dev.findObject(By.text("Añadir")) == null) dev.pressBack()
        tocar("Añadir")
        esperar("la deuda nueva llega a GitHub") { gh.datos().conceptos.any { it.nombre == "Prestamo del celular" && it.inicial == 1000000L && it.vence.length == 10 } }

        for ((i, t) in listOf("Gastos fijos", "Deudas pagadas", "Abonos (").withIndex()) {
            val o = dev.wait(Until.findObject(By.textStartsWith(t)), 5000)
            assertNotNull(t, o); o.click(); foto("${6 + i}-pestana")
        }
        // borrar un abono desde el celular
        val n = Store.d.abonos.size
        dev.findObject(By.textContains("Bicicleta"))!!.click()
        val si = dev.wait(Until.findObject(By.text("ELIMINAR")), 3000) ?: dev.findObject(By.text("Eliminar"))
        assertNotNull("confirmación de borrado", si); si.click()
        esperar("el borrado llega a GitHub") { gh.datos().abonos.size == n - 1 && gh.datos().borrados.isNotEmpty() }
        assertEquals(Store.d.canon(), gh.datos().canon())
        File(ctx.filesDir, "final.json").writeText(gh.datos().aTexto())
        File(ctx.filesDir, "final.canon").writeText(gh.datos().canon())
        foto("9-final")
    }
}
