import AppKit
import CoreGraphics
import CoreText
import Foundation
import ImageIO

private let canvasWidth: CGFloat = 600
private let canvasHeight: CGFloat = 380
private let srgbSpace = CGColorSpace(name: CGColorSpace.sRGB)!

private func srgb(_ r: CGFloat, _ g: CGFloat, _ b: CGFloat, _ a: CGFloat = 1.0) -> CGColor {
    CGColor(colorSpace: srgbSpace, components: [r, g, b, a])!
}

private func cgY(_ topY: CGFloat) -> CGFloat {
    canvasHeight - topY
}

private func cgRect(centerX: CGFloat, topCenterY: CGFloat, width: CGFloat, height: CGFloat) -> CGRect {
    CGRect(
        x: centerX - width / 2.0,
        y: cgY(topCenterY) - height / 2.0,
        width: width,
        height: height
    )
}

private struct MeasuredLine {
    let line: CTLine
    let width: CGFloat
    let ascent: CGFloat
    let descent: CGFloat

    var height: CGFloat { ascent + descent }
}

private func makeLine(_ text: String, size: CGFloat, weight: NSFont.Weight, color: CGColor) -> MeasuredLine {
    let font = NSFont.systemFont(ofSize: size, weight: weight) as CTFont
    let attributes: [CFString: Any] = [
        kCTFontAttributeName: font,
        kCTForegroundColorAttributeName: color
    ]
    let attrString = CFAttributedStringCreate(
        kCFAllocatorDefault,
        text as CFString,
        attributes as CFDictionary
    )!
    let line = CTLineCreateWithAttributedString(attrString)
    var ascent: CGFloat = 0
    var descent: CGFloat = 0
    var leading: CGFloat = 0
    let width = CGFloat(CTLineGetTypographicBounds(line, &ascent, &descent, &leading))
    return MeasuredLine(line: line, width: width, ascent: ascent, descent: descent)
}

private func drawLine(_ measured: MeasuredLine, leftX: CGFloat, topCenterY: CGFloat, in ctx: CGContext) {
    let baselineY = cgY(topCenterY) - (measured.ascent - measured.descent) / 2.0
    ctx.saveGState()
    ctx.textMatrix = .identity
    ctx.textPosition = CGPoint(x: leftX, y: baselineY)
    CTLineDraw(measured.line, ctx)
    ctx.restoreGState()
}

private func drawCenteredLine(_ measured: MeasuredLine, centerX: CGFloat, topCenterY: CGFloat, in ctx: CGContext) {
    drawLine(measured, leftX: centerX - measured.width / 2.0, topCenterY: topCenterY, in: ctx)
}

private func drawRoundedPedestal(centerX: CGFloat, topCenterY: CGFloat, scale: CGFloat, in ctx: CGContext) {
    let rect = cgRect(centerX: centerX, topCenterY: topCenterY, width: 158, height: 156)
    let path = CGPath(roundedRect: rect, cornerWidth: 26, cornerHeight: 26, transform: nil)

    ctx.saveGState()
    ctx.setShadow(
        offset: CGSize(width: 0, height: -6 * scale),
        blur: 20 * scale,
        color: srgb(0.08, 0.16, 0.34, 0.07)
    )
    ctx.addPath(path)
    ctx.setFillColor(srgb(1.0, 1.0, 1.0, 0.74))
    ctx.fillPath()
    ctx.restoreGState()

    ctx.saveGState()
    ctx.addPath(path)
    ctx.setStrokeColor(srgb(1.0, 1.0, 1.0, 0.96))
    ctx.setLineWidth(1.2)
    ctx.strokePath()
    ctx.restoreGState()
}

private func renderBackgroundImage(scale: CGFloat) throws -> CGImage {
    let pixelWidth = Int(canvasWidth * scale)
    let pixelHeight = Int(canvasHeight * scale)

    guard let ctx = CGContext(
        data: nil,
        width: pixelWidth,
        height: pixelHeight,
        bitsPerComponent: 8,
        bytesPerRow: 0,
        space: srgbSpace,
        bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    ) else {
        throw NSError(domain: "WhisperDMGBackground", code: 1, userInfo: [
            NSLocalizedDescriptionKey: "Failed to create CGContext at scale \(scale)"
        ])
    }

    ctx.setAllowsAntialiasing(true)
    ctx.setShouldAntialias(true)
    ctx.setAllowsFontSmoothing(true)
    ctx.setShouldSmoothFonts(true)
    ctx.interpolationQuality = .high
    ctx.scaleBy(x: scale, y: scale)

    // 1. Canvas Gradient (top-left -> bottom-right Frosted Pearl-Ice)
    let bgColors = [
        srgb(0.969, 0.976, 0.996), // #F7F9FE
        srgb(0.929, 0.953, 0.988), // #EDF3FC
        srgb(0.894, 0.925, 0.976)  // #E4ECF9
    ] as CFArray
    let bgLocations: [CGFloat] = [0.0, 0.5, 1.0]
    let bgGradient = CGGradient(colorsSpace: srgbSpace, colors: bgColors, locations: bgLocations)!
    ctx.drawLinearGradient(
        bgGradient,
        start: CGPoint(x: 0, y: canvasHeight),
        end: CGPoint(x: canvasWidth, y: 0),
        options: [.drawsBeforeStartLocation, .drawsAfterEndLocation]
    )

    // 2. Ambient Radial Auras
    let topLeftAura = CGGradient(
        colorsSpace: srgbSpace,
        colors: [srgb(0.45, 0.48, 0.96, 0.14), srgb(0.45, 0.48, 0.96, 0.0)] as CFArray,
        locations: [0.0, 1.0]
    )!
    ctx.drawRadialGradient(
        topLeftAura,
        startCenter: CGPoint(x: 90, y: cgY(60)),
        startRadius: 0,
        endCenter: CGPoint(x: 90, y: cgY(60)),
        endRadius: 280,
        options: []
    )

    let bottomRightAura = CGGradient(
        colorsSpace: srgbSpace,
        colors: [srgb(0.12, 0.72, 0.92, 0.14), srgb(0.12, 0.72, 0.92, 0.0)] as CFArray,
        locations: [0.0, 1.0]
    )!
    ctx.drawRadialGradient(
        bottomRightAura,
        startCenter: CGPoint(x: 520, y: cgY(330)),
        startRadius: 0,
        endCenter: CGPoint(x: 520, y: cgY(330)),
        endRadius: 290,
        options: []
    )

    // 3. Top Brand Header
    let titleLine = makeLine("Whisper", size: 20, weight: .bold, color: srgb(0.059, 0.090, 0.165))
    let badgeLine = makeLine("Universal · macOS 13+", size: 10.5, weight: .semibold, color: srgb(0.114, 0.306, 0.847))
    let badgeW = badgeLine.width + 18.0
    let badgeH = badgeLine.height + 6.0
    let headerGap: CGFloat = 8.0
    let rowW = titleLine.width + headerGap + badgeW
    let rowLeft = (canvasWidth - rowW) / 2.0
    let headerTopCenterY: CGFloat = 38.0

    drawLine(titleLine, leftX: rowLeft, topCenterY: headerTopCenterY, in: ctx)

    let badgeCenterX = rowLeft + titleLine.width + headerGap + badgeW / 2.0
    let badgeRect = cgRect(centerX: badgeCenterX, topCenterY: headerTopCenterY, width: badgeW, height: badgeH)
    let badgePath = CGPath(roundedRect: badgeRect, cornerWidth: badgeH / 2.0, cornerHeight: badgeH / 2.0, transform: nil)
    ctx.saveGState()
    ctx.addPath(badgePath)
    ctx.setFillColor(srgb(0.859, 0.918, 0.996, 0.92))
    ctx.fillPath()
    ctx.addPath(badgePath)
    ctx.setStrokeColor(srgb(0.576, 0.773, 0.992))
    ctx.setLineWidth(0.75)
    ctx.strokePath()
    ctx.restoreGState()

    drawCenteredLine(badgeLine, centerX: badgeCenterX, topCenterY: headerTopCenterY, in: ctx)

    let subtitleLine = makeLine("端到端加盐多口令汉字隐匿通信", size: 12, weight: .medium, color: srgb(0.278, 0.333, 0.412))
    drawCenteredLine(subtitleLine, centerX: canvasWidth / 2.0, topCenterY: 62.0, in: ctx)

    // 4. Left & Right Frosted Glass Drop Pedestals
    drawRoundedPedestal(centerX: 165, topCenterY: 196, scale: scale, in: ctx)
    drawRoundedPedestal(centerX: 435, topCenterY: 196, scale: scale, in: ctx)

    // 5. Center Drag-to-Install Flow
    let row1CenterY: CGFloat = 181.0
    let dot1Diameter: CGFloat = 6.0
    let dot2Diameter: CGFloat = 7.5
    let capW: CGFloat = 44.0
    let capH: CGFloat = 28.0
    let flowGap: CGFloat = 6.0
    let totalFlowW = dot1Diameter + flowGap + dot2Diameter + flowGap + capW
    let flowStartX = (canvasWidth / 2.0) - (totalFlowW / 2.0)

    let dot1Rect = cgRect(
        centerX: flowStartX + dot1Diameter / 2.0,
        topCenterY: row1CenterY,
        width: dot1Diameter,
        height: dot1Diameter
    )
    ctx.saveGState()
    ctx.setFillColor(srgb(0.145, 0.388, 0.922, 0.35))
    ctx.fillEllipse(in: dot1Rect)
    ctx.restoreGState()

    let dot2Rect = cgRect(
        centerX: flowStartX + dot1Diameter + flowGap + dot2Diameter / 2.0,
        topCenterY: row1CenterY,
        width: dot2Diameter,
        height: dot2Diameter
    )
    ctx.saveGState()
    ctx.setFillColor(srgb(0.145, 0.388, 0.922, 0.60))
    ctx.fillEllipse(in: dot2Rect)
    ctx.restoreGState()

    let capCenterX = flowStartX + dot1Diameter + flowGap + dot2Diameter + flowGap + capW / 2.0
    let capRect = cgRect(centerX: capCenterX, topCenterY: row1CenterY, width: capW, height: capH)
    let capPath = CGPath(roundedRect: capRect, cornerWidth: capH / 2.0, cornerHeight: capH / 2.0, transform: nil)

    // Capsule shadow
    ctx.saveGState()
    ctx.setShadow(
        offset: CGSize(width: 0, height: -4 * scale),
        blur: 12 * scale,
        color: srgb(0.145, 0.388, 0.922, 0.24)
    )
    ctx.addPath(capPath)
    ctx.setFillColor(srgb(0.145, 0.388, 0.922, 1.0))
    ctx.fillPath()
    ctx.restoreGState()

    // Capsule gradient fill
    ctx.saveGState()
    ctx.addPath(capPath)
    ctx.clip()
    let capGradient = CGGradient(
        colorsSpace: srgbSpace,
        colors: [
            srgb(0.145, 0.388, 0.922), // #2563EB
            srgb(0.031, 0.569, 0.698)  // #0891B2
        ] as CFArray,
        locations: [0.0, 1.0]
    )!
    ctx.drawLinearGradient(
        capGradient,
        start: CGPoint(x: capRect.minX, y: capRect.midY),
        end: CGPoint(x: capRect.maxX, y: capRect.midY),
        options: []
    )
    ctx.restoreGState()

    // White right arrow inside capsule
    let capCY = cgY(row1CenterY)
    ctx.saveGState()
    ctx.setStrokeColor(srgb(1.0, 1.0, 1.0, 1.0))
    ctx.setLineWidth(2.1)
    ctx.setLineCap(.round)
    ctx.setLineJoin(.round)
    ctx.move(to: CGPoint(x: capCenterX - 6.5, y: capCY))
    ctx.addLine(to: CGPoint(x: capCenterX + 5.5, y: capCY))
    ctx.move(to: CGPoint(x: capCenterX + 1.0, y: capCY + 4.8))
    ctx.addLine(to: CGPoint(x: capCenterX + 6.0, y: capCY))
    ctx.addLine(to: CGPoint(x: capCenterX + 1.0, y: capCY - 4.8))
    ctx.strokePath()
    ctx.restoreGState()

    let dragHintLine = makeLine("拖入右侧安装", size: 10.5, weight: .semibold, color: srgb(0.231, 0.510, 0.965))
    drawCenteredLine(dragHintLine, centerX: canvasWidth / 2.0, topCenterY: 206.0, in: ctx)

    // 6. Bottom Helper Strip
    let footerMain = makeLine("将 Whisper 拖入 Applications 文件夹即可完成安装", size: 12, weight: .semibold, color: srgb(0.200, 0.255, 0.333))
    drawCenteredLine(footerMain, centerX: canvasWidth / 2.0, topCenterY: 332.0, in: ctx)

    let footerSub = makeLine("首次打开若遇拦截：点「完成」→ 系统设置 → 隐私与安全性 → 点「仍要打开」", size: 10.5, weight: .regular, color: srgb(0.392, 0.455, 0.545))
    drawCenteredLine(footerSub, centerX: canvasWidth / 2.0, topCenterY: 350.0, in: ctx)

    guard let cgImage = ctx.makeImage() else {
        throw NSError(domain: "WhisperDMGBackground", code: 2, userInfo: [
            NSLocalizedDescriptionKey: "Failed to extract CGImage at scale \(scale)"
        ])
    }
    return cgImage
}

private func writePNG(scale: CGFloat, dpi: Int, to url: URL) throws {
    let cgImage = try renderBackgroundImage(scale: scale)

    guard let dest = CGImageDestinationCreateWithURL(
        url as CFURL,
        "public.png" as CFString,
        1,
        nil
    ) else {
        throw NSError(domain: "WhisperDMGBackground", code: 3, userInfo: [
            NSLocalizedDescriptionKey: "Failed to create PNG image destination at \(url.path)"
        ])
    }

    let properties: [CFString: Any] = [
        kCGImagePropertyDPIWidth: dpi,
        kCGImagePropertyDPIHeight: dpi
    ]
    CGImageDestinationAddImage(dest, cgImage, properties as CFDictionary)
    guard CGImageDestinationFinalize(dest) else {
        throw NSError(domain: "WhisperDMGBackground", code: 4, userInfo: [
            NSLocalizedDescriptionKey: "Failed to finalize PNG at \(url.path)"
        ])
    }
}

private func generateBackgroundTIFF(outputPath: String) throws {
    let fm = FileManager.default
    let outputURL = URL(fileURLWithPath: outputPath)
    try fm.createDirectory(at: outputURL.deletingLastPathComponent(), withIntermediateDirectories: true)

    let tmpDir = fm.temporaryDirectory.appendingPathComponent("whisper-dmg-bg-\(UUID().uuidString)", isDirectory: true)
    try fm.createDirectory(at: tmpDir, withIntermediateDirectories: true)
    defer {
        try? fm.removeItem(at: tmpDir)
    }

    let png1x = tmpDir.appendingPathComponent("background@1x.png")
    let png2x = tmpDir.appendingPathComponent("background@2x.png")

    try writePNG(scale: 1.0, dpi: 72, to: png1x)
    try writePNG(scale: 2.0, dpi: 144, to: png2x)

    let process = Process()
    process.executableURL = URL(fileURLWithPath: "/usr/bin/tiffutil")
    process.arguments = ["-cathidpicheck", png1x.path, png2x.path, "-out", outputURL.path]

    let stderrPipe = Pipe()
    process.standardError = stderrPipe
    try process.run()
    process.waitUntilExit()

    guard process.terminationStatus == 0 else {
        let errData = stderrPipe.fileHandleForReading.readDataToEndOfFile()
        let errText = String(data: errData, encoding: .utf8) ?? ""
        throw NSError(domain: "WhisperDMGBackground", code: Int(process.terminationStatus), userInfo: [
            NSLocalizedDescriptionKey: "tiffutil failed (\(process.terminationStatus)): \(errText)"
        ])
    }

    print("✅ Generated HiDPI DMG background TIFF at \(outputURL.path)")
}

guard CommandLine.arguments.count > 1 else {
    fputs("Usage: swift generate_dmg_background.swift <output-tiff-path>\n", stderr)
    exit(1)
}

try generateBackgroundTIFF(outputPath: CommandLine.arguments[1])
