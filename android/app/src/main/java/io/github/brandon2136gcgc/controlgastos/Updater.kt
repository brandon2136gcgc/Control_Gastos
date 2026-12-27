package io.github.brandon2136gcgc.controlgastos

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import android.os.Handler
import android.os.Looper
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/** Lee versiones/android.txt del repositorio, descarga el APK nuevo, comprueba su SHA-256 y lo pasa al instalador.
 *  Android solo lo acepta firmado con la misma llave. La primera vez pide confirmación. */
object Updater {
    private const val BASE = "https://raw.githubusercontent.com/brandon2136gcgc/Control_Gastos/main/"
    @Volatile var ultima = 0L
    @Volatile private var ocupado = false
    @Volatile var nota = ""
        private set
    var alCambiar: (() -> Unit)? = null
    private val principal = Handler(Looper.getMainLooper())

    fun poner(s: String) {
        nota = s
        principal.post { alCambiar?.invoke() }
    }

    /** Cada vez que se abre la app, salvo que haya buscado hace menos de un minuto. */
    fun buscar(ctx: Context) {
        val ahora = System.currentTimeMillis()
        if (BuildConfig.DEBUG || ocupado || ahora - ultima < 60000L) return
        ultima = ahora; ocupado = true
        Thread {
            try {
                val t = String(bajar("versiones/android.txt"), Charsets.UTF_8)
                val v = Regex("(?m)^version=(\\d{1,6})\\s*$").find(t)?.groupValues?.get(1)?.toInt() ?: return@Thread
                val f = Regex("(?m)^file=(versiones/ControlGastos-V\\d+\\.apk)\\s*$").find(t)?.groupValues?.get(1) ?: return@Thread
                val h = Regex("(?m)^sha256=([0-9a-fA-F]{64})\\s*$").find(t)?.groupValues?.get(1) ?: return@Thread
                if (v <= BuildConfig.VERSION_CODE) return@Thread
                poner("Descargando la V$v…")
                val apk = bajar(f)
                val hash = MessageDigest.getInstance("SHA-256").digest(apk).joinToString("") { "%02x".format(it) }
                if (!hash.equals(h, ignoreCase = true)) throw Exception("huella distinta")
                instalar(ctx.applicationContext, apk, v)
            } catch (e: Exception) {
                poner("")
                ultima = 0L   // se reintenta al volver a abrir
            } finally {
                ocupado = false
            }
        }.start()
    }

    private fun bajar(ruta: String): ByteArray {
        val c = URL(BASE + ruta).openConnection() as HttpURLConnection
        c.connectTimeout = 15000; c.readTimeout = 60000; c.useCaches = false
        try {
            if (c.responseCode != 200) throw Exception("HTTP ${c.responseCode}")
            return c.inputStream.use { it.readBytes() }
        } finally {
            c.disconnect()
        }
    }

    private fun instalar(ctx: Context, apk: ByteArray, v: Int) {
        val pi = ctx.packageManager.packageInstaller
        val p = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        p.setAppPackageName(ctx.packageName)
        if (Build.VERSION.SDK_INT >= 31) p.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
        val id = pi.createSession(p)
        pi.openSession(id).use { s ->
            s.openWrite("app.apk", 0, apk.size.toLong()).use { o -> o.write(apk); s.fsync(o) }
            val i = Intent(ctx, UpdateReceiver::class.java).putExtra("v", v)
            val fl = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0)
            s.commit(PendingIntent.getBroadcast(ctx, id, i, fl).intentSender)
        }
    }
}

class UpdateReceiver : BroadcastReceiver() {
    override fun onReceive(ctx: Context, intent: Intent) {
        val v = intent.getIntExtra("v", 0)
        when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                @Suppress("DEPRECATION")
                val c: Intent = intent.getParcelableExtra(Intent.EXTRA_INTENT) ?: return
                Updater.poner("V$v lista: confirma la instalación")
                try { ctx.startActivity(c.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (e: Exception) { }
            }
            PackageInstaller.STATUS_SUCCESS -> Updater.poner("")
            else -> { Updater.ultima = System.currentTimeMillis(); Updater.poner("No se instaló la V$v. Se volverá a intentar al abrir la app.") }   // sin volver a preguntar enseguida
        }
    }
}
