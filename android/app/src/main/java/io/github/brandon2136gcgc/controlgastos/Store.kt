package io.github.brandon2136gcgc.controlgastos

import android.content.Context
import android.util.AtomicFile
import java.io.File
import java.security.SecureRandom

/** Los datos en el teléfono. Todo se lee y se cambia desde el hilo principal. */
object Store {
    var d = Datos()
        private set
    private lateinit var archivo: AtomicFile
    private var listo = false
    var alCambiar: (() -> Unit)? = null
    private val azar = SecureRandom()

    fun abrir(ctx: Context) {
        if (listo) return
        archivo = AtomicFile(File(ctx.filesDir, "datos.json"))
        // Si el archivo existe pero no se puede leer, el error se muestra (no se empieza en blanco encima de él)
        if (archivo.baseFile.exists()) d = Datos.deTexto(String(archivo.readFully(), Charsets.UTF_8))
        listo = true
    }

    private fun escribir(x: Datos) {
        val f = archivo.startWrite()
        try {
            f.write(x.aTexto().toByteArray(Charsets.UTF_8))
            archivo.finishWrite(f)
        } catch (e: Exception) {
            archivo.failWrite(f)
            throw e
        }
    }

    /** Aplica un cambio hecho por el usuario: si no se puede guardar, no se aplica. */
    fun cambiar(accion: (Datos) -> Unit) {
        val n = Datos.deTexto(d.aTexto())
        accion(n)
        escribir(n)
        d = n
        alCambiar?.invoke()
        Sync.avisar()
    }

    /** Une lo que llegó de otro equipo y devuelve una copia del resultado. */
    fun mezclar(remoto: Datos): Datos {
        val m = Datos.unir(d, remoto)
        if (m.canon() != d.canon()) {
            escribir(m)
            d = m
            alCambiar?.invoke()
        }
        return Datos.deTexto(d.aTexto())
    }

    fun nuevoId(x: Datos): Int {
        while (true) {
            val id = 1000000 + azar.nextInt(Int.MAX_VALUE - 1000000)
            if (x.conceptos.none { it.id == id } && x.abonos.none { it.id == id } && id !in x.borrados) return id
        }
    }

    fun borrarConcepto(x: Datos, id: Int) {
        x.abonos.filter { it.conceptoId == id }.forEach { x.borrados.add(it.id) }
        x.abonos.removeAll { it.conceptoId == id }
        x.conceptos.removeAll { it.id == id }
        x.borrados.add(id)
    }

    fun borrarAbono(x: Datos, id: Int) {
        x.abonos.removeAll { it.id == id }
        x.borrados.add(id)
    }
}
