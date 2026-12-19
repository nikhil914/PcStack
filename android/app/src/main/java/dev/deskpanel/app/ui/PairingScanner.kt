package dev.deskpanel.app.ui

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Button
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.compose.LocalLifecycleOwner
import dev.deskpanel.app.scan.QrCodeAnalyzer
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

@Composable
fun PairingScanner(
    enabled: Boolean,
    onQrCode: (String) -> Unit
) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val currentOnQrCode by rememberUpdatedState(onQrCode)
    var granted by remember { mutableStateOf(hasCameraPermission(context)) }
    var askedOnce by remember { mutableStateOf(false) }
    var cameraError by remember { mutableStateOf<String?>(null) }
    var torchOn by remember { mutableStateOf(false) }
    var torchAvailable by remember { mutableStateOf(false) }
    var scanHint by remember { mutableStateOf("Point at the QR on the PC settings page.") }
    val cameraRef = remember { AtomicReference<Camera?>(null) }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        granted = it
        askedOnce = true
    }

    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                granted = hasCameraPermission(context)
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    Box(
        modifier = Modifier
            .fillMaxWidth()
            .height(320.dp)
            .background(Color(0xFF101418)),
        contentAlignment = Alignment.Center
    ) {
        when {
            !granted -> Column(
                verticalArrangement = Arrangement.spacedBy(8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                modifier = Modifier.padding(16.dp)
            ) {
                Text("Camera is used only to scan the pairing QR on the PC.", color = Color.White)
                Text(
                    "DeskPanel does not open the camera until you allow it.",
                    color = Color(0xFFB7C3CE)
                )
                val activity = context.findActivity()
                val blocked = askedOnce && activity != null &&
                    !ActivityCompat.shouldShowRequestPermissionRationale(activity, Manifest.permission.CAMERA)
                if (blocked) {
                    Button(onClick = { context.openAppSettings() }) { Text("Open app settings") }
                } else {
                    Button(onClick = {
                        askedOnce = true
                        launcher.launch(Manifest.permission.CAMERA)
                    }) { Text("Allow camera") }
                }
            }

            cameraError != null -> Text(
                cameraError.orEmpty(),
                color = Color(0xFFFF8A80),
                modifier = Modifier.padding(16.dp)
            )

            !enabled -> Text(
                "Scanner paused.",
                color = Color(0xFFB7C3CE),
                modifier = Modifier.padding(16.dp)
            )

            else -> {
                val previewView = remember {
                    PreviewView(context).apply {
                        implementationMode = PreviewView.ImplementationMode.COMPATIBLE
                        scaleType = PreviewView.ScaleType.FILL_CENTER
                    }
                }
                AndroidView(factory = { previewView }, modifier = Modifier.fillMaxSize())
                Box(
                    modifier = Modifier
                        .size(180.dp)
                        .border(2.dp, Color(0xFF7CDBD5))
                )
                Column(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .background(Color(0x99000000))
                        .padding(8.dp),
                    horizontalAlignment = Alignment.CenterHorizontally
                ) {
                    Text(scanHint, color = Color.White)
                    if (torchAvailable) {
                        TextButton(onClick = {
                            val next = !torchOn
                            cameraRef.get()?.cameraControl?.enableTorch(next)
                            torchOn = next
                        }) {
                            Text(if (torchOn) "Torch off" else "Torch on", color = Color.White)
                        }
                    }
                }

                DisposableEffect(lifecycleOwner, previewView) {
                    val session = CameraBindSession(
                        context = context,
                        lifecycleOwner = lifecycleOwner,
                        previewView = previewView,
                        onQrCode = { text ->
                            scanHint = "QR found, pairing…"
                            currentOnQrCode(text)
                        },
                        onError = { message -> cameraError = message },
                        onCamera = { camera ->
                            cameraRef.set(camera)
                            torchAvailable = camera.cameraInfo.hasFlashUnit()
                        }
                    )
                    session.start()
                    onDispose {
                        cameraRef.get()?.cameraControl?.enableTorch(false)
                        cameraRef.set(null)
                        session.dispose()
                    }
                }
            }
        }
    }
}

private class CameraBindSession(
    private val context: Context,
    private val lifecycleOwner: LifecycleOwner,
    private val previewView: PreviewView,
    private val onQrCode: (String) -> Unit,
    private val onError: (String) -> Unit,
    private val onCamera: (Camera) -> Unit
) {
    private val disposed = AtomicBoolean(false)
    private val executor = Executors.newSingleThreadExecutor()
    private val mainExecutor = ContextCompat.getMainExecutor(context)
    private val providerRef = AtomicReference<ProcessCameraProvider?>(null)
    private val future = ProcessCameraProvider.getInstance(context)

    fun start() {
        future.addListener({
            if (disposed.get()) {
                unbindIfReady()
                return@addListener
            }
            try {
                val provider = future.get()
                providerRef.set(provider)
                if (disposed.get()) {
                    provider.unbindAll()
                    return@addListener
                }
                bind(provider)
            } catch (failure: Exception) {
                if (!disposed.get()) {
                    onError(
                        "The camera could not start (${failure.message ?: failure.javaClass.simpleName}). " +
                            "Paste the QR payload below."
                    )
                }
            }
        }, mainExecutor)
    }

    fun dispose() {
        disposed.set(true)
        unbindIfReady()
        if (!future.isDone) {
            future.addListener({ unbindIfReady() }, mainExecutor)
        }
        executor.shutdown()
    }

    private fun bind(cameraProvider: ProcessCameraProvider) {
        val selector = listOf(
            CameraSelector.DEFAULT_BACK_CAMERA,
            CameraSelector.DEFAULT_FRONT_CAMERA
        ).firstOrNull { runCatching { cameraProvider.hasCamera(it) }.getOrDefault(false) }
        if (selector == null) {
            onError("No camera found. Paste the QR payload below.")
            return
        }
        val preview = Preview.Builder().build().also {
            it.surfaceProvider = previewView.surfaceProvider
        }
        val analysis = ImageAnalysis.Builder()
            .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
            .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_YUV_420_888)
            .build()
        analysis.setAnalyzer(executor, QrCodeAnalyzer { text ->
            previewView.post { onQrCode(text) }
        })
        cameraProvider.unbindAll()
        val camera = cameraProvider.bindToLifecycle(lifecycleOwner, selector, preview, analysis)
        onCamera(camera)
    }

    private fun unbindIfReady() {
        val provider = providerRef.get()
            ?: if (future.isDone) runCatching { future.get() }.getOrNull() else null
        if (provider != null) {
            providerRef.compareAndSet(null, provider)
        }
        runCatching { provider?.unbindAll() }
    }
}

private fun hasCameraPermission(context: Context): Boolean =
    ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
        PackageManager.PERMISSION_GRANTED

private fun Context.findActivity(): Activity? {
    var current: Context? = this
    while (current is ContextWrapper) {
        if (current is Activity) return current
        current = current.baseContext
    }
    return null
}

private fun Context.openAppSettings() {
    startActivity(
        Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null))
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    )
}
