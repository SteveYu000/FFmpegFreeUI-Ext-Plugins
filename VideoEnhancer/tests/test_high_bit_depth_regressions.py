"""验证移植的 RGB48 协议、编码选项、低位码值及 NCNN 缓冲区生命周期。"""

import importlib.util
import os
from pathlib import Path
import sys
import tempfile
import unittest

BACKEND = os.environ.get("VIDEOENHANCER_TEST_RVE_BACKEND")
FFMPEG = os.environ.get("VIDEOENHANCER_TEST_FFMPEG")
if BACKEND:
    sys.path.insert(0, BACKEND)


@unittest.skipUnless(BACKEND and FFMPEG, "需要隔离后端和 FFmpeg 路径")
class HighBitDepthRegressions(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        import numpy as np
        from src.utils import PixelFormat
        cls.np, cls.pixel = np, PixelFormat

    def test_preview_progress_and_pause_without_a_consumer(self):
        from unittest.mock import patch
        from src.FFmpeg import InformationWriteOut
        writer = InformationWriteOut(None, 3, None, 1, 1, 1, 1, 5)
        with patch("src.FFmpeg.np.frombuffer", side_effect=AssertionError("无预览时不应转换帧")):
            writer.setPreviewFrame(bytes(6))
            with patch.object(writer, "realTimePrint") as progress, \
                 patch.object(writer.pausedManager, "pause_manager", return_value=True), \
                 patch("src.FFmpeg.time.sleep", side_effect=lambda _: writer.stopWriting()):
                writer.writeOutInformation()
                progress.assert_not_called()
                self.assertTrue(writer.get_is_paused())
                writer.stop = False
                writer.setFramesRendered(2)
                writer.writeOutInformation()
        self.assertIsNone(writer.previewFrame)
        self.assertIn("Current Frame: 2", progress.call_args.args[0])

    def test_cuda_output_matches_sync_rgb48_and_flushes_last_frame(self):
        import queue
        from types import SimpleNamespace
        from unittest.mock import Mock
        import torch
        from src.utils.Frame import Frame
        if not torch.cuda.is_available():
            self.skipTest("需要 CUDA")
        path = Path(BACKEND) / 'rve-ordered-backend.py'
        spec = importlib.util.spec_from_file_location('ordered_output', path)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        sink = queue.Queue()
        info = Mock()
        output = module._FrameOutput(SimpleNamespace(informationHandler=info,
                                  writeBuffer=SimpleNamespace(writeQueue=sink)))
        expected = []
        for i, (width, dtype) in enumerate(((32, torch.float32), (32, torch.float16), (64, torch.float32))):
            frame = Frame('pytorch', width, 16, 'cuda', 0, False, str(dtype).split('.')[-1])
            tensor = torch.linspace(-0.1, 1.1, 3 * width * 16, device='cuda', dtype=dtype).reshape(1, 3, 16, width)
            frame.set_frame_tensor(tensor.roll(i, -1))
            expected.append(frame._torch_utils.tensor_to_frame(frame._tensor).tobytes())
            output.submit(frame, i)
            self.assertEqual(sink.qsize(), i)
        output.flush()
        output.flush()
        self.assertEqual([sink.get_nowait() for _ in expected], expected)
        self.assertTrue(sink.empty())
        self.assertEqual([c.args[0] for c in info.setPreviewFrame.call_args_list], expected)
        self.assertEqual([c.args[0] for c in info.setFramesRendered.call_args_list], [0, 1, 2])

    def test_rgb48_queue_capacity_at_output_size(self):
        import queue
        from unittest.mock import patch
        from src import FFmpegBuffers as buffers
        for w, h, scale, expected in ((320, 180, 2, 25), (1920, 1080, 1, 10),
                                      (1920, 1080, 2, 2), (1920, 1080, 4, 1)):
            with self.subTest(output=(w * scale, h * scale)), \
                 patch.object(buffers.FFmpegWrite, 'command', return_value=[]), \
                 patch.object(buffers, 'subprocess_popen_without_terminal'):
                writer = buffers.FFmpegWrite('in', 'out.mkv', w, h, 0, 1, 24, '18', '128k',
                                            'gbrp16le', True, '', False, False, scale, 1, 1,
                                            None, None, None, False, False, False,
                                            ffmpeg_log_file=os.devnull)
                for index in range(expected):
                    writer.writeQueue.put_nowait(index)
                with self.assertRaises(queue.Full):
                    writer.writeQueue.put_nowait(expected)
                self.assertEqual(list(range(expected)), [writer.writeQueue.get_nowait() for _ in range(expected)])

    def test_preview_shared_memory_pixels(self):
        from multiprocessing.shared_memory import SharedMemory
        from unittest.mock import patch
        from src.FFmpeg import InformationWriteOut
        from src.utils.Util import padFrame
        np = self.np
        pixels = np.array([0, 128, 129, 32768, 65407, 65535], dtype=np.uint16)
        for hdr, border in ((False, False), (False, True), (True, False)):
            with self.subTest(hdr=hdr, border=border):
                expected = pixels.tobytes() if hdr else np.rint(pixels / 257.0).astype(np.uint8).tobytes()
                if border:
                    expected = padFrame(expected, 4, 3, 2, 1)
                memory = SharedMemory(create=True, size=len(expected))
                try:
                    writer = InformationWriteOut(memory.name, len(expected), None,
                                                 4 if border else 2, 3 if border else 1,
                                                 2, 1, 3, border, hdr)
                    try:
                        writer.setPreviewFrame(bytes(12))
                        writer.setPreviewFrame(pixels.tobytes())
                        writer.setFramesRendered(1)
                        with patch.object(writer, "realTimePrint"), \
                             patch("src.FFmpeg.time.sleep", side_effect=lambda _: writer.stopWriting()):
                            writer.writeOutInformation()
                        self.assertEqual(bytes(memory.buf), expected)
                    finally:
                        writer.shm.close()
                finally:
                    memory.close()
                    memory.unlink()

    def test_video_stream_specifiers_and_last_option(self):
        for codec in ("-c", "-c:0", "-codec:0", "-c:v:0", "-codec:v:0", "-vcodec"):
            for pixel in ("-pix_fmt", "-pix_fmt:0", "-pix_fmt:v", "-pix_fmt:v:0"):
                args = [codec, "ffv1", pixel, "+gbrp16le", "-c:a", "copy"]
                self.assertEqual(self.pixel.high_depth_encoder_args(args, FFMPEG), args)
        args = ["-c:v", "libx264", "-c:0", "ffv1", "-pix_fmt:v", "yuv420p10le", "-pix_fmt:0", "gbrp16le"]
        self.assertEqual(self.pixel.high_depth_encoder_args(args, FFMPEG), args)

    def test_explicit_high_depth_format_is_preserved(self):
        for codec, pixel in (("ffv1", "yuv444p12le"), ("libsvtav1", "yuv420p10le"), ("png", "rgb48be")):
            args = ["-c:v", codec, "-pix_fmt:v", pixel]
            self.assertEqual(self.pixel.high_depth_encoder_args(args, FFMPEG), args)

    def test_video_summary_uses_channel_depth_from_actual_format(self):
        from src.utils.VideoInfo import FFMpegInfoWrapper
        info = FFMpegInfoWrapper.__new__(FFMpegInfoWrapper)
        info.ffmpeg_path = FFMPEG
        info.ffmpeg_output_stripped = ""
        for pixel, depth in (("yuv420p", 8), ("yuv420p10le", 10), ("yuv444p12le", 12),
                             ("gbrp16le", 16), ("rgb48be", 16), ("rgba64be", 16), ("gray16le", 16)):
            info.stream_line = f"Stream #0:0: Video: rawvideo, {pixel}, 64x64"
            self.assertEqual(info.get_bit_depth(), depth, pixel)

    def test_input_format_is_not_promoted_as_output(self):
        args = ["-pix_fmt", "rgb48le", "-i", "pipe:0", "-c:v", "ffv1", "-pix_fmt:v", "gbrp16le"]
        self.assertEqual(self.pixel.high_depth_encoder_args(args, FFMPEG), args)




    def test_ncnn_rife_compatibility_is_explicitly_eight_bit(self):
        np = self.np
        rgb48 = np.array([0, 257, 32768, 32896, 65535], dtype=np.uint16)
        rgb24 = self.pixel.to_uint8_compat(rgb48)
        np.testing.assert_array_equal(rgb24, np.array([0, 1, 128, 128, 255], dtype=np.uint8))
        np.testing.assert_array_equal(self.pixel.to_uint16(rgb24),
                                      np.array([0, 257, 32896, 32896, 65535], dtype=np.uint16))

    def test_ncnn_rife_frame_bridge_and_scene_cut(self):
        from unittest.mock import patch
        from src.ncnn.InterpolateNCNN import InterpolateRIFENCNN
        from src.utils.Frame import Frame
        np = self.np

        class NativeRife:
            def __init__(self):
                self.inputs = []
            def process_bytes(self, first, second, timestep):
                self.inputs.append((first, second, timestep))
                self.assert_bytes(first)
                self.assert_bytes(second)
                return second
            @staticmethod
            def assert_bytes(data):
                if not isinstance(data, bytes) or len(data) != 2 * 2 * 3:
                    raise AssertionError("NCNN native interface must receive RGB24 bytes")
            def patch_pause(self):
                pass

        with patch.object(InterpolateRIFENCNN, "_load"):
            model = InterpolateRIFENCNN("rife-v4.25", width=2, height=2, interpolateFactor=3)
        model.render = NativeRife()
        frames = [Frame("ncnn", 2, 2, "cpu", 0, False, "float32").set_frame_np(
            np.full((2, 2, 3), value, np.uint16)) for value in (32768, 50001, 12345, 40000)]
        originals = [frame.get_frame_bytes() for frame in frames]
        self.assertEqual(list(model(frames[0])), [])
        outputs = list(model(frames[1]))
        self.assertEqual(len(outputs), 2)
        expected = self.pixel.to_uint16(self.pixel.to_uint8_compat(frames[1].get_frame_np()))
        for frame in outputs:
            np.testing.assert_array_equal(frame.get_frame_np(), expected)
            self.assertEqual(len(frame.get_frame_bytes()), 2 * 2 * 3 * 2)
        self.assertIsInstance(model.frame0, bytes)
        cut = list(model(frames[2], transition=True))
        self.assertEqual(cut, [frames[2], frames[2]])
        self.assertEqual(model.frame0, self.pixel.to_uint8_compat(frames[2].get_frame_np()).tobytes())
        self.assertEqual(len(list(model(frames[3]))), 2)
        self.assertEqual([frame.get_frame_bytes() for frame in frames], originals)

    def test_ncnn_borrowed_input_lives_until_extraction(self):
        import weakref
        from types import SimpleNamespace
        from src.ncnn.UpscaleFloat import NCNNImageUpscaler
        np = self.np
        class BorrowedMat:
            def __init__(self, array):
                self.value = weakref.ref(array)
        class Extractor:
            def input(self, name, mat):
                self.mat = mat
                return 0
            def extract(self, name):
                value = self.mat.value()
                if value is None:
                    raise RuntimeError("NCNN 输入缓冲区已提前释放")
                return 0, value.copy()
        model = NCNNImageUpscaler.__new__(NCNNImageUpscaler)
        model.ncnn = SimpleNamespace(Mat=BorrowedMat)
        model.net = SimpleNamespace(create_extractor=Extractor)
        model.input_name, model.output_name = "input", "output"
        source = np.arange(48, dtype=np.uint16).reshape(4, 4, 3) * 1000
        np.testing.assert_array_equal(model._run(source), source)

    def test_scene_thresholds_keep_their_original_scale(self):
        from src.utils.SceneDetect import SceneDetect
        from src.utils.Frame import Frame
        for method in ("mean", "mean_diff", "mean_segmented", "pyscenedetect"):
            detector = SceneDetect(sceneChangeMethod=method, sceneChangeSensitivity=4)
            result = []
            for level in (100, 101, 255):
                frame = Frame("onnx", 32, 32, "cpu", 0, False, "float32").set_frame_np(
                    self.np.full((32, 32, 3), level, self.np.uint8))
                result.append(bool(detector.detect(frame)))
            self.assertFalse(result[1], method)
            self.assertTrue(result[2], method)

    def test_resized_frame_uses_current_tensor_dimensions(self):
        from src.utils.Frame import Frame
        frame = Frame("pytorch", 4, 2, "cpu", 0, False, "float32").set_frame_np(
            self.np.full((2, 4, 3), 65535, self.np.uint16))
        frame.resize_frame(8, 4)
        tensor = frame.get_frame_tensor()
        self.assertEqual(tuple(tensor.shape), (1, 3, 4, 8))
        self.assertEqual(float(tensor.min()), 1.0)

    def test_known_tensorrt_fp16_models_fall_back_to_fp32(self):
        from src.pytorch.UpscaleTorch import _resolve_upscale_precision
        for name in (
            "PTH/AniSD-DC-DAT2-97500-2x.pth",
            "ONNX/AniSD-DC-DAT2-97500-fp32FO-2x.onnx",
            "PTH/AniToon-RPLKSRL-280K-2x.pth",
            "PTH/APISR-GRL-GAN-generator-4x.pth",
        ):
            self.assertEqual(_resolve_upscale_precision(name, "tensorrt", "float16"), "float32")
        self.assertEqual(
            _resolve_upscale_precision("PTH/Ani4K-Compact-35000-2x.pth", "tensorrt", "float16"),
            "float16",
        )

    def test_fp32_frame_roundtrip_preserves_all_65536_codes(self):
        from src.utils.Frame import Frame
        np = self.np
        source = np.arange(65536, dtype=np.uint16).reshape(256, 256, 1).repeat(3, axis=2)
        import torch
        for device in (("cpu", "cuda") if torch.cuda.is_available() else ("cpu",)):
            with self.subTest(device=device):
                frame = Frame("pytorch", 256, 256, device, 0, False, "float32").set_frame_bytes(source.tobytes())
                tensor = frame.get_frame_tensor()
                output = frame.get_dummy_frame().set_frame_tensor(tensor).get_frame_bytes()
                self.assertEqual(output, source.tobytes())


    def test_temporal_windows_and_writer_preserve_4096_levels(self):
        import subprocess
        from src.temporal_video import iter_video_windows, RawVideoWriter
        np = self.np
        with tempfile.TemporaryDirectory(dir=Path(BACKEND).parent) as folder:
            folder = Path(folder)
            source, output = folder / "source.mkv", folder / "output.mkv"
            sample = np.rint(np.linspace(0, 65535, 4096)).astype(np.uint16).reshape(64, 64, 1).repeat(3, 2)
            frames = np.stack([np.roll(sample, index, axis=0) for index in range(9)])
            subprocess.run([FFMPEG, "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb48le",
                            "-s:v", "64x64", "-r", "25", "-i", "pipe:0", "-c:v", "ffv1",
                            "-pix_fmt", "gbrp16le", str(source)], input=frames.astype("<u2").tobytes(), check=True)
            fps, windows = iter_video_windows(str(source), 4, 1, FFMPEG)
            writer = RawVideoWriter(FFMPEG, str(source), str(output),
                                    "-c:v ffv1 -pix_fmt gbrp16le -an -sn -dn", fps, 64, 64, True)
            emitted = []
            try:
                for window in windows:
                    active = window.frames[window.emit_start:window.emit_end]
                    emitted.extend(active)
                    writer.write(active)
                writer.close()
            except BaseException:
                writer.abort()
                raise
            np.testing.assert_array_equal(np.stack(emitted), frames)
            raw = subprocess.check_output([FFMPEG, "-v", "error", "-i", str(output),
                                           "-f", "rawvideo", "-pix_fmt", "rgb48le", "pipe:1"])
            np.testing.assert_array_equal(np.frombuffer(raw, dtype="<u2").reshape(frames.shape), frames)

    def test_real_onnx_tiling_retains_4096_levels(self):
        import onnx
        from onnx import helper, TensorProto, numpy_helper
        from src.onnx.UpscaleONNX import UpscaleONNX
        np = self.np
        with tempfile.TemporaryDirectory(dir=Path(BACKEND).parent) as folder:
            path = Path(folder) / "2x_identity.onnx"
            graph = helper.make_graph(
                [helper.make_node("Resize", ["input", "", "scales"], ["output"], mode="nearest",
                                  coordinate_transformation_mode="asymmetric", nearest_mode="floor")],
                "rgb48", [helper.make_tensor_value_info("input", TensorProto.FLOAT, [1, 3, "h", "w"])],
                [helper.make_tensor_value_info("output", TensorProto.FLOAT, [1, 3, "oh", "ow"])],
                [numpy_helper.from_array(np.array([1, 1, 2, 2], np.float32), "scales")])
            model = helper.make_model(graph, opset_imports=[helper.make_opsetid("", 18)])
            model.ir_version = 9
            onnx.save(model, path)
            source = np.rint(np.linspace(0, 65535, 4096)).astype(np.uint16).reshape(64, 64, 1).repeat(3, axis=2)
            upscaler = UpscaleONNX(str(path), device="cpu", width=64, height=64, tilesize=16)
            output = np.frombuffer(upscaler(source), dtype=np.uint16).reshape(128, 128, 3)
            np.testing.assert_array_equal(output, source.repeat(2, axis=0).repeat(2, axis=1))
            self.assertEqual(np.unique(output[:, :, 0]).size, 4096)


class HygieneRegressions(unittest.TestCase):
    """验证不依赖外部后端的本地源码安全与清理回归。"""

    def test_tensorrt_handler_does_not_delete_source_directory_files(self):
        root = Path(__file__).resolve().parent.parent / "Backend"
        handler = (root / "third-party" / "RVE" / "high-bit-depth" / "src" / "pytorch" / "TensorRTHandler.py").read_text(encoding="utf-8")
        converter = (root / "embedded-tools" / "convert_tensorrt.py").read_text(encoding="utf-8")
        self.assertNotIn("os.remove(model_path)", handler)
        self.assertNotIn("TorchTensorRTHandler(os.path.dirname(checkpoint)", converter)
        self.assertIn("TorchTensorRTHandler(os.path.dirname(output)", converter)

    def test_launcher_sets_sys_pycache_prefix_and_profile_isolation(self):
        launcher = (Path(__file__).resolve().parent.parent / "Backend" / "embedded-tools" / "rve-ext-launch.py").read_text(encoding="utf-8")
        self.assertIn("sys.pycache_prefix", launcher)
        self.assertIn('os.environ["USERPROFILE"]', launcher)
        self.assertIn('os.environ["PYTHONNOUSERSITE"]', launcher)

    def test_ffmpeg_buffers_uses_temporary_log_file_with_finally_close(self):
        buffers = (Path(__file__).resolve().parent.parent / "Backend" / "third-party" / "RVE" / "high-bit-depth" / "src" / "FFmpegBuffers.py").read_text(encoding="utf-8")
        self.assertIn("tempfile.TemporaryFile(", buffers)
        self.assertIn("self.ffmpeg_log.close()", buffers)
        self.assertNotIn('ffmpeg_log_file: str = "ffmpeg_log.txt"', buffers)


if __name__ == "__main__":
    unittest.main()
