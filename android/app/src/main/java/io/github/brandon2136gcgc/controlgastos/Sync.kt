package io.github.brandon2136gcgc.controlgastos

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.KeyStore
import java.util.concurrent.FutureTask
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

class SyncException(m: String) : Exception(m)

/** Sincronización con el repositorio privado Control_Gastos_Datos (mismas reglas que Sync.cs). */
object Sync {
    enum class Estado { DESCONECTADO, SINCRONIZANDO, AL_DIA, SIN_CONEXION, ERROR }

    const val REPO = "Control_Gastos_Datos"
    var api = "https://api.github.com"
    @Volatile var token: String? = null; private set
    @Volatile var login: String? = null; private set
    @Volatile var estado = Estado.DESCONECTADO; private set
    @Volatile var mensaje = ""; private set
    @Volatile var ultima = 0L; private set
    @Volatile var visible = false
    var alCambiar: (() -> Unit)? = null

    private val principal = Handler(Looper.getMainLooper())
    private val aviso = Semaphore(0)
    private val candado = Any()
    private var etag: String? = null
    private var sha: String? = null
    private var canonRemoto: String? = null
    private var hilo: Thread? = null

    fun iniciar(ctx: Context) {
        visible = true
        if (hilo == null) {
            token = Llavero.leer(ctx)
            hilo = Thread({ bucle() }, "sync").apply { isDaemon = true; start() }
        }
        avisar()
    }

    /** Al salir de la app se hace un último ciclo por si quedó algo sin enviar; luego espera a que vuelva. */
    fun pausar() {
        visible = false
        avisar()
    }

    fun avisar() { aviso.release() }

    private fun bucle() {
        while (true) {
            var espera = 5000L
            if (token != null) {
                try {
                    synchronized(candado) { if (token != null) ciclo() }
                } catch (e: SyncException) {
                    poner(Estado.ERROR, e.message ?: ""); espera = 60000L
                } catch (e: IOException) {
                    poner(Estado.SIN_CONEXION, "Sin conexión: los cambios se enviarán al volver internet."); espera = 15000L
                } catch (e: Exception) {
                    poner(Estado.ERROR, e.message ?: e.toString()); espera = 30000L
                }
            }
            if (visible) aviso.tryAcquire(espera, TimeUnit.MILLISECONDS) else aviso.acquire()
            aviso.drainPermits()
        }
    }

    private fun poner(e: Estado, m: String) {
        estado = e; mensaje = m
        principal.post { alCambiar?.invoke() }
    }

    /** Comprueba el token y, si sirve, lo guarda. Llamar fuera del hilo principal. */
    fun conectar(ctx: Context, nuevo: String) {
        synchronized(candado) {
            val antes = token
            val loginAntes = login
            try {
                token = nuevo; login = null; etag = null; sha = null; canonRemoto = null
                identificar()
                Llavero.guardar(ctx, nuevo)
            } catch (e: Exception) {
                token = antes; login = loginAntes
                throw e
            }
        }
        avisar()
    }

    fun desconectar(ctx: Context) {
        synchronized(candado) {
            token = null; login = null; etag = null; sha = null; canonRemoto = null
            Llavero.borrar(ctx)
        }
        poner(Estado.DESCONECTADO, "")
    }

    private fun identificar() {
        var r = pedir("GET", "/user")
        if (r.codigo != 200) throw fallo(r.codigo, "comprobar el token")
        val quien = JSONObject(r.cuerpo).getString("login")
        r = pedir("GET", "/repos/$quien/$REPO")
        if (r.codigo == 404) throw SyncException("No se encontró el repositorio $quien/$REPO, o el token no tiene acceso a él.")
        if (r.codigo != 200) throw fallo(r.codigo, "abrir el repositorio de datos")
        if (!JSONObject(r.cuerpo).optBoolean("private", false))
            throw SyncException("El repositorio $REPO es público y cualquiera vería tus gastos. Cámbialo a privado en GitHub para poder sincronizar.")
        login = quien
    }

    private fun ciclo() {
        if (login == null) {
            poner(Estado.SINCRONIZANDO, "Conectando…")
            identificar()
        }
        val ruta = "/repos/$login/$REPO/contents/datos.json"
        for (intento in 0 until 5) {
            var r = pedir("GET", ruta, null, etag)
            val remoto: Datos
            when (r.codigo) {
                200 -> {
                    val o = JSONObject(r.cuerpo)
                    sha = o.getString("sha")
                    remoto = Datos.deTexto(String(Base64.decode(o.getString("content"), Base64.DEFAULT), Charsets.UTF_8))
                    if (remoto.version > Datos.FORMATO) throw SyncException("Los datos los guardó una versión más nueva de la app. Actualiza esta para seguir sincronizando.")
                    canonRemoto = remoto.canon()
                }
                404 -> { sha = null; canonRemoto = null; remoto = Datos() }
                304 -> remoto = Datos()   // sin novedades: mezclar con vacío deja lo local
                else -> throw fallo(r.codigo, "leer los datos")
            }
            val nuevoEtag = if (r.codigo == 200) r.etag else etag

            val tarea = FutureTask { Store.mezclar(remoto) }
            principal.post(tarea)
            val mezcla = tarea.get()
            etag = nuevoEtag
            val canon = mezcla.canon()
            if (canon == canonRemoto) {
                ultima = System.currentTimeMillis()
                poner(Estado.AL_DIA, "")
                return
            }
            poner(Estado.SINCRONIZANDO, "Enviando cambios…")
            val envio = JSONObject().put("message", "Actualizar datos (celular)")
                .put("content", Base64.encodeToString(mezcla.aTexto().toByteArray(Charsets.UTF_8), Base64.NO_WRAP))
            sha?.let { envio.put("sha", it) }
            etag = null
            r = pedir("PUT", ruta, envio.toString())
            if (r.codigo == 200 || r.codigo == 201) {
                sha = JSONObject(r.cuerpo).getJSONObject("content").getString("sha")
                canonRemoto = canon
                ultima = System.currentTimeMillis()
                poner(Estado.AL_DIA, "")
                return
            }
            if (r.codigo != 409 && r.codigo != 422) throw fallo(r.codigo, "guardar los datos")
            Thread.sleep(300L * (intento + 1))   // otro equipo guardó antes: leer y mezclar otra vez
        }
        avisar()
    }

    private fun fallo(s: Int, que: String) = SyncException(when (s) {
        401 -> "GitHub no acepta el token: está mal copiado, venció o fue eliminado."
        403, 404 -> "El token no tiene permiso para $que. Necesita acceso a $REPO con Contents en \"Read and write\"."
        429 -> "GitHub pidió esperar un momento. Se reintenta solo."
        else -> "GitHub respondió $s al $que. Se reintenta solo."
    })

    private class Resp(val codigo: Int, val cuerpo: String, val etag: String?)

    private fun pedir(metodo: String, ruta: String, cuerpo: String? = null, siCambia: String? = null): Resp {
        val c = URL(api + ruta).openConnection() as HttpURLConnection
        try {
            c.requestMethod = metodo
            c.connectTimeout = 15000; c.readTimeout = 15000
            c.useCaches = false; c.instanceFollowRedirects = false
            c.setRequestProperty("User-Agent", "ControlGastos")
            c.setRequestProperty("Accept", "application/vnd.github+json")
            c.setRequestProperty("X-GitHub-Api-Version", "2022-11-28")
            c.setRequestProperty("Authorization", "Bearer $token")
            if (siCambia != null) c.setRequestProperty("If-None-Match", siCambia)
            if (cuerpo != null) {
                val b = cuerpo.toByteArray(Charsets.UTF_8)
                c.doOutput = true
                c.setRequestProperty("Content-Type", "application/json")
                c.setFixedLengthStreamingMode(b.size)
                c.outputStream.use { it.write(b) }
            }
            val s = c.responseCode
            val st = if (s >= 400) c.errorStream else if (s == 304) null else c.inputStream
            val texto = st?.use { String(it.readBytes(), Charsets.UTF_8) } ?: ""
            return Resp(s, texto, c.getHeaderField("ETag"))
        } finally {
            c.disconnect()
        }
    }
}

/** Guarda el token cifrado con una llave que nunca sale del almacén seguro de Android. */
private object Llavero {
    private const val ALIAS = "token"
    private fun prefs(ctx: Context) = ctx.getSharedPreferences("sync", Context.MODE_PRIVATE)

    private fun llave(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val g = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        g.init(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
        return g.generateKey()
    }

    fun guardar(ctx: Context, t: String) {
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, llave())
        val dato = c.doFinal(t.toByteArray(Charsets.UTF_8))
        prefs(ctx).edit().putString("iv", Base64.encodeToString(c.iv, Base64.NO_WRAP)).putString("token", Base64.encodeToString(dato, Base64.NO_WRAP)).apply()
    }

    fun leer(ctx: Context): String? = try {
        val iv = prefs(ctx).getString("iv", null)
        val dato = prefs(ctx).getString("token", null)
        if (iv == null || dato == null) null else {
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.DECRYPT_MODE, llave(), GCMParameterSpec(128, Base64.decode(iv, Base64.NO_WRAP)))
            String(c.doFinal(Base64.decode(dato, Base64.NO_WRAP)), Charsets.UTF_8)
        }
    } catch (e: Exception) {
        null
    }

    fun borrar(ctx: Context) { prefs(ctx).edit().clear().apply() }
}
