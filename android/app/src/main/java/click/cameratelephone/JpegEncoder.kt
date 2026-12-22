package click.cameratelephone

import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import androidx.camera.core.ImageProxy
import java.io.ByteArrayOutputStream

/** Convertit une image YUV de la caméra en JPEG. Utilisé par un seul fil : les tampons sont réemployés. */
class JpegEncoder {
    private var nv21 = ByteArray(0)
    private var u = ByteArray(0)
    private var v = ByteArray(0)
    private val output = ByteArrayOutputStream(512 * 1024)

    fun encode(image: ImageProxy, quality: Int): ByteArray {
        val width = image.width
        val height = image.height
        val size = width * height * 3 / 2
        if (nv21.size != size) nv21 = ByteArray(size)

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
        var target = width * height
        for (row in 0 until height / 2) {
            var iu = row * planeU.rowStride
            var iv = row * planeV.rowStride
            for (column in 0 until width / 2) {
                nv21[target++] = v[iv]
                nv21[target++] = u[iu]
                iu += planeU.pixelStride
                iv += planeV.pixelStride
            }
        }
        output.reset()
        YuvImage(nv21, ImageFormat.NV21, width, height, null)
            .compressToJpeg(Rect(0, 0, width, height), quality, output)
        return output.toByteArray()
    }
}
