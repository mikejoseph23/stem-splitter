// M1 engine spike, route 3: a tiny C ABI over Core ML for the htdemucs network
// (STFT outside the graph). Called from C# with P/Invoke; see Harness/CoreMLModel.cs.
//
// Build (no admin):  native/spikes/engine/coreml-shim/build.sh
//
// Every function returns 0 on success; on failure it writes one readable sentence
// into err (NUL-terminated, at most errLen bytes) and returns non-zero / nil.

import CoreML
import Foundation

private let seg = 343_980
private let bins = 2048
private let frames = 336

private final class Engine {
    let model: MLModel
    let sources: Int
    init(model: MLModel, sources: Int) { self.model = model; self.sources = sources }
}

private func fail(_ message: String, _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) {
    guard let err, errLen > 0 else { return }
    let bytes = Array(message.utf8.prefix(Int(errLen) - 1))
    for (i, b) in bytes.enumerated() { err[i] = CChar(bitPattern: b) }
    err[bytes.count] = 0
}

/// Compiles an .mlpackage into an .mlmodelc folder at dst (replaced if present).
@_cdecl("scm_compile")
public func scm_compile(_ src: UnsafePointer<CChar>, _ dst: UnsafePointer<CChar>,
                        _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> Int32 {
    do {
        let tmp = try MLModel.compileModel(at: URL(fileURLWithPath: String(cString: src)))
        let target = URL(fileURLWithPath: String(cString: dst))
        let fm = FileManager.default
        if fm.fileExists(atPath: target.path) { try fm.removeItem(at: target) }
        try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
        try fm.moveItem(at: tmp, to: target)
        return 0
    } catch {
        fail("Core ML could not compile the model: \(error.localizedDescription)", err, errLen)
        return 1
    }
}

/// units: 0 CPU only, 1 CPU and GPU, 2 all (includes the Neural Engine), 3 CPU and Neural Engine.
@_cdecl("scm_load")
public func scm_load(_ path: UnsafePointer<CChar>, _ units: Int32, _ sources: Int32,
                     _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> UnsafeMutableRawPointer? {
    let config = MLModelConfiguration()
    switch units {
    case 0: config.computeUnits = .cpuOnly
    case 2: config.computeUnits = .all
    case 3: config.computeUnits = .cpuAndNeuralEngine
    default: config.computeUnits = .cpuAndGPU
    }
    do {
        let model = try MLModel(contentsOf: URL(fileURLWithPath: String(cString: path)), configuration: config)
        return Unmanaged.passRetained(Engine(model: model, sources: Int(sources))).toOpaque()
    } catch {
        fail("Core ML could not load the model: \(error.localizedDescription)", err, errLen)
        return nil
    }
}

@_cdecl("scm_free")
public func scm_free(_ handle: UnsafeMutableRawPointer?) {
    guard let handle else { return }
    Unmanaged<Engine>.fromOpaque(handle).release()
}

/// Copies a float32 MLMultiArray of the expected shape into dst, honouring its strides.
private func copyOut(_ a: MLMultiArray, _ dst: UnsafeMutablePointer<Float>, _ shape: [Int]) -> Bool {
    guard a.dataType == .float32, a.shape.map({ $0.intValue }) == shape else { return false }
    let strides = a.strides.map { $0.intValue }
    var contiguous = true
    var expect = 1
    for d in stride(from: shape.count - 1, through: 0, by: -1) {
        if shape[d] > 1 && strides[d] != expect { contiguous = false }
        expect *= shape[d]
    }
    let count = shape.reduce(1, *)
    a.withUnsafeBufferPointer(ofType: Float.self) { src in
        if contiguous {
            dst.update(from: src.baseAddress!, count: count)
            return
        }
        // General strided copy; the last axis is walked in a tight loop.
        let rank = shape.count
        var idx = [Int](repeating: 0, count: rank)
        let inner = shape[rank - 1], innerStride = strides[rank - 1]
        var out = 0
        while out < count {
            var base = 0
            for d in 0..<(rank - 1) { base += idx[d] * strides[d] }
            for i in 0..<inner { dst[out + i] = src[base + i * innerStride] }
            out += inner
            var d = rank - 2
            while d >= 0 {
                idx[d] += 1
                if idx[d] < shape[d] { break }
                idx[d] = 0
                d -= 1
            }
        }
    }
    return true
}

/// One window. mix [1, 2, seg] and spec [1, 4, bins, frames] in; specOut
/// [1, S, 4, bins, frames] and waveOut [1, S, 2, seg] out. All float32, C order.
@_cdecl("scm_predict")
public func scm_predict(_ handle: UnsafeMutableRawPointer,
                        _ mix: UnsafeMutablePointer<Float>, _ spec: UnsafeMutablePointer<Float>,
                        _ specOut: UnsafeMutablePointer<Float>, _ waveOut: UnsafeMutablePointer<Float>,
                        _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> Int32 {
    let engine = Unmanaged<Engine>.fromOpaque(handle).takeUnretainedValue()
    let s = engine.sources
    do {
        let mixArr = try MLMultiArray(dataPointer: mix, shape: [1, 2, seg as NSNumber],
                                      dataType: .float32,
                                      strides: [2 * seg as NSNumber, seg as NSNumber, 1])
        let specArr = try MLMultiArray(dataPointer: spec, shape: [1, 4, bins as NSNumber, frames as NSNumber],
                                       dataType: .float32,
                                       strides: [4 * bins * frames as NSNumber, bins * frames as NSNumber,
                                                 frames as NSNumber, 1])
        let input = try MLDictionaryFeatureProvider(dictionary: [
            "mix": MLFeatureValue(multiArray: mixArr),
            "spec": MLFeatureValue(multiArray: specArr),
        ])
        let result = try autoreleasepool { try engine.model.prediction(from: input) }
        guard let so = result.featureValue(for: "spec_out")?.multiArrayValue,
              let wo = result.featureValue(for: "wave_out")?.multiArrayValue else {
            fail("The model has no spec_out or wave_out output.", err, errLen)
            return 2
        }
        guard copyOut(so, specOut, [1, s, 4, bins, frames]), copyOut(wo, waveOut, [1, s, 2, seg]) else {
            fail("The model's outputs have an unexpected shape or type.", err, errLen)
            return 3
        }
        return 0
    } catch {
        fail("Core ML prediction failed: \(error.localizedDescription)", err, errLen)
        return 1
    }
}
