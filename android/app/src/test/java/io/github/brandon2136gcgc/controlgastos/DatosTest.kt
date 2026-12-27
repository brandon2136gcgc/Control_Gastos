package io.github.brandon2136gcgc.controlgastos

import org.junit.Assert.assertEquals
import org.junit.Test
import java.util.Base64

class DatosTest {
    /** casos.txt lo genera el .exe: la mezcla en Android debe dar exactamente lo mismo. */
    @Test fun mezclaIgualQueWindows() {
        val l = javaClass.classLoader!!.getResource("casos.txt")!!.readText(Charsets.UTF_8).trimEnd().split("\n")
        assertEquals(180, l.size)
        for (i in l.indices step 3) {
            val a = Datos.deTexto(l[i]); val b = Datos.deTexto(l[i + 1])
            val esperado = String(Base64.getDecoder().decode(l[i + 2].trim()), Charsets.UTF_8)
            assertEquals("caso ${i / 3}", esperado, Datos.unir(a, b).canon())
            assertEquals("caso ${i / 3} al revés", esperado, Datos.unir(b, a).canon())
            assertEquals("ida y vuelta ${i / 3}", a.canon(), Datos.deTexto(a.aTexto()).canon())
        }
    }

    @Test fun pagoUnicoPorMes() {
        val d = Datos()
        val c = Concepto(id = 1, nombre = "Prestamo", esDeuda = true, inicial = 1000000, vence = "2027-01-10")
        d.conceptos.add(c)
        assertEquals(Pair(0L, 0L), d.pagoDelMes(c, "2026-12-27"))
        assertEquals(Pair(1000000L, 0L), d.pagoDelMes(c, "2027-01-03"))
        assertEquals(Pair(0L, 1000000L), d.pagoDelMes(c, "2027-01-20"))
        d.abonos.add(Abono(id = 2, conceptoId = 1, valor = 400000))
        assertEquals(600000L, d.saldo(c))
    }

    /** estados.txt lo genera el .exe: datos y, en la línea siguiente, el estado de cada concepto en cada fecha. */
    @Test fun rojoYVerdeIgualQueWindows() {
        val l = javaClass.classLoader!!.getResource("estados.txt")!!.readText(Charsets.UTF_8).trimEnd().split("\n")
        assertEquals(80, l.size)
        for (i in l.indices step 2) {
            val d = Datos.deTexto(l[i])
            for (r in l[i + 1].split(";")) {
                val (id, q, hoy) = r.split(",")
                val p = d.pago(d.conceptos.first { it.id == id.toInt() }, q.toInt(), hoy)
                assertEquals("caso ${i / 2}", r, "$id,$q,$hoy,${p.estado},${if (p.estado == 0) "" else p.vence},${p.pagos.map { it.id }.sorted().joinToString("+")}")
            }
        }
    }

    /** dias.txt lo genera el .exe: día de pago de las dos quincenas de cada mes, de 2026 a 2060. */
    @Test fun diasDePagoIgualQueWindows() {
        val l = javaClass.classLoader!!.getResource("dias.txt")!!.readText(Charsets.UTF_8).trimEnd().split("\n")
        assertEquals(840, l.size)
        for (x in l) { val (mes, q, dia) = x.split(","); assertEquals("$mes quincena $q", dia, Datos().diaPago(q.toInt(), mes)) }
        assertEquals("viernes 29/01", Fmt.diaSemana("2027-01-29"))
    }

    @Test fun quincenas() {
        val d = Datos()
        fun c(q15: Long, q30: Long, v: String = "", i: Long = 1000) = Concepto(id = d.conceptos.size + 1, esDeuda = true, inicial = i, q15 = q15, q30 = q30, vence = v).also { d.conceptos.add(it) }
        val hoy = "2026-12-27"
        assertEquals(listOf(1, 2, 3, 0), listOf(c(5, 0), c(0, 5), c(5, 5), c(0, 0)).map { d.quincenas(it, hoy) })
        assertEquals(listOf(1, 2, 1, 2), listOf("2027-01-15", "2027-01-16", "2027-03-01", "2026-12-10").map { d.quincenas(c(0, 0, it), hoy) })
        val pag = c(0, 0, "2026-12-10"); d.abonos.add(Abono(id = 99, conceptoId = pag.id, valor = 1000))
        assertEquals(1, d.quincenas(pag, hoy))
        val dos = d.conceptos[2]; val solo15 = d.conceptos[0]
        fun a(t: String, f: String = "") = Abono(tipo = t, fecha = f)
        assertEquals(2, d.quincenaAbono(a("Cuota quincena 30", "2026-12-01"), solo15, hoy))
        assertEquals(1, d.quincenaAbono(a("Otro valor", "2026-12-20"), solo15, hoy))
        assertEquals(2, d.quincenaAbono(a("Otro valor", "2026-12-20"), dos, hoy))
        assertEquals(1, d.quincenaAbono(a("Otro valor", "2026-12-15"), null, hoy))
        assertEquals(3, d.quincenaAbono(a("Pago total"), dos, hoy))
        assertEquals(0, d.quincenaAbono(a("Pago total"), null, hoy))
    }

    /** Mismo caso que se comprueba en el .exe (total.ps1). */
    @Test fun totalDelMes() {
        val d = Datos()
        fun c(id: Int, deuda: Boolean, a: Long, b: Long, v: String = "", ini: Long = 1000) = d.conceptos.add(Concepto(id, "C$id", deuda, ini, a, b, v, "2026-12-01"))
        c(1, true, 100, 200); c(2, false, 30, 0); c(3, false, 0, 40); c(4, true, 0, 0, "2027-01-20", 700); c(5, true, 0, 0); c(6, true, 50, 50, "", 10)
        fun a(id: Int, con: Int, f: String, t: String) = d.abonos.add(Abono(id, con, f, 10, t))
        a(10, 2, "2027-01-14", "Cuota quincena 15"); a(11, 2, "2027-01-15", "Cuota quincena 15"); a(12, 3, "2027-01-05", "Cuota quincena 30"); a(13, 6, "2026-12-20", "Otro valor")
        fun r(q: Int, hoy: String) = d.totalMes(q, hoy).joinToString(" ") { "${it.c.id}:${it.valor}:${it.estado}" }
        assertEquals("1:100:1 2:30:2", r(1, "2027-01-15"))
        assertEquals("1:200:0 3:40:0 4:700:0", r(2, "2027-01-15"))
        assertEquals("1:200:1 3:40:1 4:700:1", r(2, "2027-01-29"))
        assertEquals("1:200:0 3:40:2", r(2, "2026-12-29"))   // el pago del 5 de enero cubre el 30 de diciembre
    }

    @Test fun formatos() {
        assertEquals("$ 1.000.000", Fmt.money(1000000))
        assertEquals("-$ 415.800", Fmt.money(-415800))
        assertEquals("$ 0", Fmt.money(0))
        assertEquals("27/12/2026", Fmt.fecha("2026-12-27"))
        assertEquals("Sin fecha", Fmt.fecha(""))
    }
}
