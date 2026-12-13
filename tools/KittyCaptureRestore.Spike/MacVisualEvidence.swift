import AppKit
import CoreGraphics
import Foundation
import ImageIO

func fail(_ message: String) -> Never {
    fputs(message + "\n", stderr)
    exit(2)
}

func readImage(_ path: String) -> CGImage {
    let url = URL(fileURLWithPath: path)
    guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
          let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else {
        fail("Cannot decode PNG: \(path)")
    }
    return image
}

func rgba(_ image: CGImage) -> [UInt8] {
    let width = image.width
    let height = image.height
    let count = width * height * 4
    let bytes = UnsafeMutablePointer<UInt8>.allocate(capacity: count)
    defer { bytes.deallocate() }
    guard let context = CGContext(
        data: bytes,
        width: width,
        height: height,
        bitsPerComponent: 8,
        bytesPerRow: width * 4,
        space: CGColorSpaceCreateDeviceRGB(),
        bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    ) else {
        fail("Cannot create RGBA bitmap context")
    }
    context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
    return Array(UnsafeBufferPointer(start: bytes, count: count))
}

func writePNG(_ pixels: [UInt8], width: Int, height: Int, path: String) {
    let data = Data(pixels)
    guard let provider = CGDataProvider(data: data as CFData),
          let image = CGImage(
            width: width,
            height: height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: width * 4,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
            provider: provider,
            decode: nil,
            shouldInterpolate: false,
            intent: .defaultIntent
          ) else {
        fail("Cannot encode diff bitmap")
    }
    let rep = NSBitmapImageRep(cgImage: image)
    guard let png = rep.representation(using: .png, properties: [:]) else {
        fail("Cannot encode diff PNG")
    }
    do { try png.write(to: URL(fileURLWithPath: path)) }
    catch { fail("Cannot write diff PNG: \(error)") }
}

let args = Array(CommandLine.arguments.dropFirst())
guard let action = args.first else { fail("Usage: display-info | diff BEFORE AFTER DIFF | count PNG R G B [TOLERANCE]") }

switch action {
case "display-info":
    if NSScreen.screens.isEmpty {
        print("display=none")
    } else {
        for (index, screen) in NSScreen.screens.enumerated() {
            let frame = screen.frame
            let scale = screen.backingScaleFactor
            print("display[\(index)]=logical:\(Int(frame.width))x\(Int(frame.height)); scale:\(scale); pixels:\(Int(frame.width * scale))x\(Int(frame.height * scale))")
        }
    }
case "diff":
    guard args.count == 4 else { fail("diff requires BEFORE AFTER DIFF paths") }
    let before = readImage(args[1])
    let after = readImage(args[2])
    guard before.width == after.width && before.height == after.height else {
        fail("Screenshot dimensions differ: \(before.width)x\(before.height) vs \(after.width)x\(after.height)")
    }
    let a = rgba(before)
    let b = rgba(after)
    var output = [UInt8](repeating: 0, count: a.count)
    var different = 0
    for pixel in 0..<(before.width * before.height) {
        let offset = pixel * 4
        let changed = (0..<3).contains { abs(Int(a[offset + $0]) - Int(b[offset + $0])) > 2 }
        if changed {
            different += 1
            output[offset] = 255
            output[offset + 1] = 0
            output[offset + 2] = 0
        }
        output[offset + 3] = 255
    }
    writePNG(output, width: before.width, height: before.height, path: args[3])
    print("different_pixels=\(different); total_pixels=\(before.width * before.height)")
case "count":
    guard args.count == 5 || args.count == 6,
          let red = UInt8(args[2]), let green = UInt8(args[3]), let blue = UInt8(args[4]) else {
        fail("count requires PNG path and RGB values [tolerance]")
    }
    let tolerance = args.count == 6 ? (UInt8(args[5]) ?? 0) : 0
    let image = readImage(args[1])
    let pixels = rgba(image)
    var count = 0
    for pixel in 0..<(image.width * image.height) {
        let offset = pixel * 4
        if abs(Int(pixels[offset]) - Int(red)) <= Int(tolerance),
           abs(Int(pixels[offset + 1]) - Int(green)) <= Int(tolerance),
           abs(Int(pixels[offset + 2]) - Int(blue)) <= Int(tolerance) {
            count += 1
        }
    }
    print(count)
default:
    fail("Unknown action: \(action)")
}
