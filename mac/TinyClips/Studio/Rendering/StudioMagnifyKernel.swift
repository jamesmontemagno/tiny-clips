import CoreImage
import Foundation
import Metal

/// A Metal processor (not a stitchable kernel) also works on Intel GPUs without dynamic libraries.
/// Core Image supplies a fresh, already masked input texture. Only the pipeline is cached.
final class StudioMagnifyKernel: CIImageProcessorKernel {
    private struct Unavailable: LocalizedError {
        var errorDescription: String? { "Studio could not render the Magnify lens." }
    }

    private static let lock = NSLock()
    private static var pipelines: [UInt64: MTLComputePipelineState] = [:]

    private static func pipeline(on device: MTLDevice) throws -> MTLComputePipelineState {
        try lock.withLock {
            if let cached = pipelines[device.registryID] { return cached }
            guard let url = Bundle.main.url(forResource: "StudioMagnify", withExtension: "hlsl") else { throw Unavailable() }
            let source = try String(contentsOf: url, encoding: .utf8)
            let library = try device.makeLibrary(source: source, options: nil)
            guard let shader = library.makeFunction(name: "studioMagnify") else { throw Unavailable() }
            let state = try device.makeComputePipelineState(function: shader)
            pipelines[device.registryID] = state
            return state
        }
    }

    static func layer(_ lens: StudioResolvedAnnotation, from source: CIImage, canvas: CGRect) throws -> CIImage {
        let x = CGFloat(lens.anchor.x), y = canvas.maxY - CGFloat(lens.anchor.y)
        let radius = CGFloat(lens.radius)
        let reach = radius * 1.16 + 0.5
        let extent = CGRect(x: x - reach, y: y - reach, width: 2 * reach, height: 2 * reach).integral.intersection(canvas)
        return try apply(withExtent: extent, inputs: [source], arguments: [
            "lens": CIVector(x: x, y: y, z: radius, w: lens.lens.zoom),
            "options": CIVector(x: lens.lens.glassOptics ? 1 : 0, y: CGFloat(lens.opacity)),
        ])
    }

    override class var synchronizeInputs: Bool { false }

    override class func roi(forInput input: Int32, arguments: [String: Any]?, outputRect: CGRect) -> CGRect {
        guard let lens = arguments?["lens"] as? CIVector else { return .null }
        // All three channels bend inward; include neighboring pixels for interpolation.
        let reach = lens.z / lens.w + 2
        return CGRect(x: lens.x - reach, y: lens.y - reach, width: 2 * reach, height: 2 * reach).integral
    }

    override class func process(with inputs: [CIImageProcessorInput]?, arguments: [String: Any]?, output: CIImageProcessorOutput) throws {
        guard let lens = arguments?["lens"] as? CIVector, let style = arguments?["options"] as? CIVector,
              let input = inputs?.first, let source = input.metalTexture, let target = output.metalTexture,
              let buffer = output.metalCommandBuffer else { throw Unavailable() }
        let pipeline = try pipeline(on: buffer.device)
        guard let encoder = buffer.makeComputeCommandEncoder() else { throw Unavailable() }
        // A processor can receive just one tile. Convert the common Core Image focus into
        // top-left coordinates relative to each of the two texture regions independently.
        var geometry = SIMD4<Float>(Float(lens.x - input.region.minX), Float(input.region.maxY - lens.y), Float(lens.z), Float(lens.w))
        var options = SIMD4<Float>(Float(style.x), Float(style.y), Float(lens.x - output.region.minX), Float(output.region.maxY - lens.y))
        encoder.setComputePipelineState(pipeline)
        encoder.setTexture(source, index: 0)
        encoder.setTexture(target, index: 1)
        encoder.setBytes(&geometry, length: MemoryLayout<SIMD4<Float>>.stride, index: 0)
        encoder.setBytes(&options, length: MemoryLayout<SIMD4<Float>>.stride, index: 1)
        encoder.dispatchThreadgroups(MTLSize(width: (target.width + 15) / 16, height: (target.height + 15) / 16, depth: 1),
                                     threadsPerThreadgroup: MTLSize(width: 16, height: 16, depth: 1))
        encoder.endEncoding()
    }
}
