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

    @Test fun formatos() {
        assertEquals("$ 1.000.000", Fmt.money(1000000))
        assertEquals("-$ 415.800", Fmt.money(-415800))
        assertEquals("$ 0", Fmt.money(0))
        assertEquals("27/12/2026", Fmt.fecha("2026-12-27"))
        assertEquals("Sin fecha", Fmt.fecha(""))
    }
}
