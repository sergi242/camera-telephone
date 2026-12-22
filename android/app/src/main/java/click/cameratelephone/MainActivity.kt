package click.cameratelephone

import android.Manifest
import android.annotation.SuppressLint
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Process
import android.provider.Settings
import android.util.Range
import android.util.Size
import android.view.OrientationEventListener
import android.view.Surface
import android.view.WindowManager
import android.widget.Button
import android.widget.TextView
import androidx.activity.ComponentActivity
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.AspectRatio
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.TorchState
import androidx.camera.core.resolutionselector.AspectRatioStrategy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.core.content.ContextCompat
import org.json.JSONObject
import java.net.Inet4Address
import java.net.NetworkInterface
import java.security.SecureRandom
import java.util.UUID
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class MainActivity : ComponentActivity() {
    private lateinit var status: TextView
    private lateinit var details: TextView
    private lateinit var preview: PreviewView
    private lateinit var torchButton: Button
    private lateinit var server: PhoneServer
    private lateinit var orientation: OrientationEventListener
    private lateinit var encoding: ExecutorService
    private val network = Executors.newSingleThreadExecutor()
    private lateinit var encoder: JpegEncoder

    private var provider: ProcessCameraProvider? = null
    private var camera: Camera? = null
    private var analysis: ImageAnalysis? = null
    private var peer: String? = null
    private var error: String? = null
    private var rotation = Surface.ROTATION_0

    @Volatile private var code = ""
    @Volatile private var front = false
    @Volatile private var height = 720
    @Volatile private var torch = false
    @Volatile private var hasTorch = false

    private val prefs by lazy { getSharedPreferences("camera", MODE_PRIVATE) }

    private val permission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) openCamera() else refresh()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.main)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        status = findViewById(R.id.status)
        details = findViewById(R.id.details)
        preview = findViewById(R.id.preview)
        torchButton = findViewById(R.id.torch)
        preview.scaleType = PreviewView.ScaleType.FIT_CENTER
        encoding = Executors.newSingleThreadExecutor { task ->
            Thread({ Process.setThreadPriority(Process.THREAD_PRIORITY_DISPLAY); task.run() }, "camera")
        }
        encoder = JpegEncoder { turns, jpeg -> server.sendFrame(turns, jpeg) }

        val id = prefs.getString("id", null) ?: UUID.randomUUID().toString().also {
            prefs.edit().putString("id", it).apply()
        }
        code = prefs.getString("code", null) ?: createCode()

        server = PhoneServer(
            id = id,
            name = "${Build.MANUFACTURER} ${Build.MODEL}",
            code = { code },
            state = {
                JSONObject().put("facing", if (front) "front" else "back")
                    .put("height", height).put("torch", torch).put("hasTorch", hasTorch)
            },
            onControl = { change -> runOnUiThread { apply(change) } },
            onPeer = { name -> runOnUiThread { peer = name; refresh() } },
            onError = { message -> runOnUiThread { error = message; refresh() } },
        )
        orientation = object : OrientationEventListener(this) {
            override fun onOrientationChanged(degrees: Int) {
                if (degrees == ORIENTATION_UNKNOWN) return
                // Marge de 60° autour de la position actuelle : évite les bascules à 45°.
                val held = (360 - rotation * 90) % 360
                val gap = Math.abs((degrees - held + 540) % 360 - 180)
                if (gap <= 60) return
                rotation = when ((degrees + 45) / 90 % 4) {
                    1 -> Surface.ROTATION_270
                    2 -> Surface.ROTATION_180
                    3 -> Surface.ROTATION_90
                    else -> Surface.ROTATION_0
                }
                analysis?.targetRotation = rotation
            }
        }

        findViewById<Button>(R.id.flip).setOnClickListener { apply(JSONObject().put("facing", if (front) "back" else "front")) }
        torchButton.setOnClickListener { apply(JSONObject().put("torch", !torch)) }
        findViewById<Button>(R.id.newCode).setOnClickListener {
            code = createCode()
            server.disconnect()
            refresh()
        }
        status.setOnClickListener {
            if (!allowed()) startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null)))
        }
        if (allowed()) openCamera() else permission.launch(Manifest.permission.CAMERA)
    }

    override fun onStart() {
        super.onStart()
        error = null
        server.start()
        orientation.enable()
        if (allowed() && provider == null) openCamera()
        refresh()
    }

    override fun onStop() {
        // Android coupe la caméra d'une app cachée : fermer aussi la liaison.
        server.stop()
        orientation.disable()
        super.onStop()
    }

    override fun onDestroy() {
        provider?.unbindAll()
        encoding.shutdown()
        encoding.awaitTermination(500, TimeUnit.MILLISECONDS)
        encoder.close()
        network.shutdown()
        super.onDestroy()
    }

    private fun allowed() = ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

    private fun createCode(): String {
        val created = "%06d".format(SecureRandom().nextInt(1_000_000))
        prefs.edit().putString("code", created).apply()
        return created
    }

    private fun apply(change: JSONObject) {
        var rebind = false
        when (change.optString("facing")) {
            "front" -> if (!front) { front = true; rebind = true }
            "back" -> if (front) { front = false; rebind = true }
        }
        val wanted = change.optInt("height")
        if ((wanted == 720 || wanted == 1080) && wanted != height) { height = wanted; rebind = true }
        if (rebind) bind()
        if (change.has("torch")) camera?.takeIf { it.cameraInfo.hasFlashUnit() }?.cameraControl?.enableTorch(change.optBoolean("torch"))
    }

    private fun openCamera() {
        val future = ProcessCameraProvider.getInstance(this)
        future.addListener({
            provider = future.get()
            bind()
        }, ContextCompat.getMainExecutor(this))
    }

    @SuppressLint("SetTextI18n")
    private fun bind() {
        val provider = provider ?: return
        if (isDestroyed) return
        val wanted = if (front) CameraSelector.DEFAULT_FRONT_CAMERA else CameraSelector.DEFAULT_BACK_CAMERA
        val selector = if (provider.hasCamera(wanted)) wanted else CameraSelector.Builder().build()
        val resolution = ResolutionSelector.Builder()
            .setAspectRatioStrategy(AspectRatioStrategy(AspectRatio.RATIO_16_9, AspectRatioStrategy.FALLBACK_RULE_AUTO))
            .setResolutionStrategy(ResolutionStrategy(Size(height * 16 / 9, height),
                ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER))
            .build()
        val view = Preview.Builder().setResolutionSelector(resolution)
            .setTargetFrameRate(Range(30, 30)) // sinon la caméra ralentit dès que la lumière baisse
            .build()
        view.surfaceProvider = preview.surfaceProvider
        val frames = ImageAnalysis.Builder()
            .setResolutionSelector(resolution)
            .setTargetRotation(rotation)
            .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
            .build()
        frames.setAnalyzer(encoding, ::analyze)
        analysis = frames
        torch = false
        try {
            provider.unbindAll()
            val opened = provider.bindToLifecycle(this, selector, view, frames)
            camera = opened
            hasTorch = opened.cameraInfo.hasFlashUnit()
            opened.cameraInfo.torchState.removeObservers(this)
            opened.cameraInfo.torchState.observe(this) {
                torch = it == TorchState.ON
                torchButton.text = if (torch) "Éteindre" else "Lampe"
                publish()
            }
        } catch (e: IllegalArgumentException) {
            camera = null
            hasTorch = false
            error = "Caméra indisponible : ${e.message}"
        }
        publish()
        refresh()
    }

    private fun publish() { if (!network.isShutdown) network.execute { server.sendState() } }

    private fun analyze(image: ImageProxy) {
        image.use {
            if (!server.connected) return
            encoder.offer(it, if (height == 1080) 75 else 82)
        }
    }

    private fun refresh() {
        torchButton.isEnabled = hasTorch
        status.text = when {
            !allowed() -> "Caméra non autorisée. Touchez ici, puis Autorisations."
            error != null -> error
            peer != null -> "En direct sur $peer"
            else -> "Prêt. Ouvrez Caméra Téléphone sur le PC."
        }
        details.text = "Code : ${code.take(3)} ${code.drop(3)}\nAdresse : ${address() ?: "pas de Wi-Fi, utilisez le câble"}"
    }

    private fun address(): String? = NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
        .filter { it.isUp && !it.isLoopback && !it.isPointToPoint && !it.name.startsWith("rmnet") }
        .sortedByDescending { it.name.startsWith("wlan") }
        .flatMap { it.inetAddresses.toList() }
        .firstOrNull { it is Inet4Address && it.isSiteLocalAddress }?.hostAddress
}
