package click.cameratelephone

import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import android.os.Process
import androidx.camera.core.ImageProxy
import java.io.ByteArrayOutputStream
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.Callable
import java.util.concurrent.ExecutionException
import java.util.concurrent.Executors

/**
 * Convertit les images YUV de la caméra en JPEG sur plusieurs cœurs : un seul ne tient pas 30 images/s.
 * [offer] s'appelle toujours depuis le même fil ; [onJpeg] reçoit les images dans l'ordre.
 */
class JpegEncoder(private val onJpeg: (Int, ByteArray) -> Unit) {
    private class Slot {
        var nv21 = ByteArray(0)
        val output = ByteArrayOutputStream(512 * 1024)
    }

    private val free = ArrayBlockingQueue<Slot>(WORKERS).apply { repeat(WORKERS) { add(Slot()) } }
    private val workers = Executors.newFixedThreadPool(WORKERS) { task ->
        Thread({
            // Sans cette priorité, Android place ces fils sur les cœurs lents.
            Process.setThreadPriority(Process.THREAD_PRIORITY_DISPLAY)
            task.run()
        }, "jpeg")
    }
    private val order = Executors.newSingleThreadExecutor()
    private var u = ByteArray(0)
    private var v = ByteArray(0)

    fun offer(image: ImageProxy, quality: Int) {
        val slot = free.poll() ?: return // tous occupés : on saute cette image
        val width = image.width
        val height = image.height
        val turns = image.imageInfo.rotationDegrees / 90
        copy(image, slot)
        val job = workers.submit(Callable {
            try {
                slot.output.reset()
                YuvImage(slot.nv21, ImageFormat.NV21, width, height, null)
                    .compressToJpeg(Rect(0, 0, width, height), quality, slot.output)
                slot.output.toByteArray()
            } finally {
                free.add(slot)
            }
        })
        order.execute {
            try { onJpeg(turns, job.get()) } catch (_: ExecutionException) { }
        }
    }

    fun close() {
        workers.shutdown()
        order.shutdown()
    }

    private fun copy(image: ImageProxy, slot: Slot) {
        val width = image.width
        val height = image.height
        val size = width * height * 3 / 2
        if (slot.nv21.size != size) slot.nv21 = ByteArray(size)
        val nv21 = slot.nv21

        val y = image.planes[0]
        for (row in 0 until height) {
            y.buffer.position(row * y.rowStride)
            y.buffer.get(nv21, row * width, width)
        }
        val planeU = image.planes[1]
        val planeV = image.planes[2]
        if (u.size < planeU.buffer.capacity()) u = ByteArray(planeU.buffer.capacity())
        if (v.size < planeV.buffer.capacity()) v = ByteArray(planeV.buffer.capacity())
        planeU.buffer.run { rewind(); get(u, 0, remaining()) }
        planeV.buffer.run { rewind(); get(v, 0, remaining()) }
        val u = u
        val v = v
        val strideU = planeU.rowStride
        val strideV = planeV.rowStride
        val stepU = planeU.pixelStride
        val stepV = planeV.pixelStride
        var target = width * height
        for (row in 0 until height / 2) {
            var iu = row * strideU
            var iv = row * strideV
            for (column in 0 until width / 2) {
                nv21[target++] = v[iv]
                nv21[target++] = u[iu]
                iu += stepU
                iv += stepV
            }
        }
    }

    private companion object { const val WORKERS = 4 }
}
