import AppKit
import ImageIO
import SwiftUI

struct WhisperDMGBackgroundView: View {
    private let width: CGFloat = 600
    private let height: CGFloat = 380

    var body: some View {
        ZStack {
            // 1. High-contrast Apple Liquid Glass Frosted Pearl-Ice canvas
            LinearGradient(
                colors: [
                    Color(red: 0.969, green: 0.976, blue: 0.996), // #F7F9FE
                    Color(red: 0.929, green: 0.953, blue: 0.988), // #EDF3FC
                    Color(red: 0.894, green: 0.925, blue: 0.976)  // #E4ECF9
                ],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )

            // Top-left indigo-periwinkle radial aura
            Circle()
                .fill(
                    RadialGradient(
                        colors: [
                            Color(red: 0.45, green: 0.48, blue: 0.96).opacity(0.14),
                            Color.clear
                        ],
                        center: .center,
                        startRadius: 10,
                        endRadius: 280
                    )
                )
                .frame(width: 560, height: 560)
                .position(x: 90, y: 60)

            // Bottom-right cyan-sky radial aura
            Circle()
                .fill(
                    RadialGradient(
                        colors: [
                            Color(red: 0.12, green: 0.72, blue: 0.92).opacity(0.14),
                            Color.clear
                        ],
                        center: .center,
                        startRadius: 10,
                        endRadius: 290
                    )
                )
                .frame(width: 580, height: 580)
                .position(x: 520, y: 330)

            // 2. Top Brand Header
            VStack(spacing: 4) {
                HStack(spacing: 8) {
                    Text("Whisper")
                        .font(.system(size: 20, weight: .bold))
                        .foregroundColor(Color(red: 0.059, green: 0.090, blue: 0.165)) // #0F172A

                    Text("Universal · macOS 13+")
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundColor(Color(red: 0.114, green: 0.306, blue: 0.847)) // #1D4ED8
                        .padding(.horizontal, 9)
                        .padding(.vertical, 3)
                        .background(
                            Capsule()
                                .fill(Color(red: 0.859, green: 0.918, blue: 0.996).opacity(0.9)) // #DBEAFE
                        )
                        .overlay(
                            Capsule()
                                .strokeBorder(Color(red: 0.576, green: 0.773, blue: 0.992), lineWidth: 0.5) // #93C5FD
                        )
                }

                Text("端到端加盐多口令汉字隐匿通信")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(Color(red: 0.278, green: 0.333, blue: 0.412)) // #475569
            }
            .position(x: width / 2, y: 50)

            // 3. Left & Right Frosted Glass Drop Pedestals
            dropPedestal
                .position(x: 165, y: 196)

            dropPedestal
                .position(x: 435, y: 196)

            // 4. Center Drag-to-Install Flow
            VStack(spacing: 6) {
                HStack(spacing: 6) {
                    Circle()
                        .fill(Color(red: 0.145, green: 0.388, blue: 0.922).opacity(0.35))
                        .frame(width: 6, height: 6)

                    Circle()
                        .fill(Color(red: 0.145, green: 0.388, blue: 0.922).opacity(0.60))
                        .frame(width: 7.5, height: 7.5)

                    Capsule()
                        .fill(
                            LinearGradient(
                                colors: [
                                    Color(red: 0.145, green: 0.388, blue: 0.922), // #2563EB
                                    Color(red: 0.031, green: 0.569, blue: 0.698)  // #0891B2
                                ],
                                startPoint: .leading,
                                endPoint: .trailing
                            )
                        )
                        .frame(width: 44, height: 28)
                        .overlay(
                            Image(systemName: "arrow.right")
                                .font(.system(size: 13, weight: .bold))
                                .foregroundColor(.white)
                        )
                        .shadow(
                            color: Color(red: 0.145, green: 0.388, blue: 0.922).opacity(0.22),
                            radius: 8,
                            x: 0,
                            y: 4
                        )
                }

                Text("拖入右侧安装")
                    .font(.system(size: 10.5, weight: .semibold))
                    .foregroundColor(Color(red: 0.231, green: 0.510, blue: 0.965)) // #3B82F6
            }
            .position(x: 300, y: 192)

            // 5. Bottom Helper Strip
            VStack(spacing: 4) {
                Text("将 Whisper 拖入 Applications 文件夹即可完成安装")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(Color(red: 0.200, green: 0.255, blue: 0.333)) // #334155

                Text("首次打开若遇系统安全提示，请在访达中右键点击图标并选择「打开」")
                    .font(.system(size: 10.5, weight: .regular))
                    .foregroundColor(Color(red: 0.392, green: 0.455, blue: 0.545)) // #64748B
            }
            .position(x: width / 2, y: 340)
        }
        .frame(width: width, height: height)
    }

    private var dropPedestal: some View {
        RoundedRectangle(cornerRadius: 26, style: .continuous)
            .fill(Color.white.opacity(0.72))
            .frame(width: 158, height: 156)
            .overlay(
                RoundedRectangle(cornerRadius: 26, style: .continuous)
                    .strokeBorder(Color.white, lineWidth: 1.2)
            )
            .shadow(
                color: Color(red: 0.08, green: 0.16, blue: 0.34).opacity(0.06),
                radius: 14,
                x: 0,
                y: 6
            )
    }
}

@MainActor
func renderPNG(scale: CGFloat, dpi: Int, to url: URL) throws {
    let renderer = ImageRenderer(content: WhisperDMGBackgroundView())
    renderer.scale = scale
    guard let cgImage = renderer.cgImage else {
        throw NSError(domain: "WhisperDMGBackground", code: 1, userInfo: [
            NSLocalizedDescriptionKey: "Failed to render DMG background at scale \(scale)"
        ])
    }

    guard let dest = CGImageDestinationCreateWithURL(
        url as CFURL,
        "public.png" as CFString,
        1,
        nil
    ) else {
        throw NSError(domain: "WhisperDMGBackground", code: 2, userInfo: [
            NSLocalizedDescriptionKey: "Failed to create PNG image destination at \(url.path)"
        ])
    }

    let properties: [CFString: Any] = [
        kCGImagePropertyDPIWidth: dpi,
        kCGImagePropertyDPIHeight: dpi
    ]
    CGImageDestinationAddImage(dest, cgImage, properties as CFDictionary)
    guard CGImageDestinationFinalize(dest) else {
        throw NSError(domain: "WhisperDMGBackground", code: 3, userInfo: [
            NSLocalizedDescriptionKey: "Failed to finalize PNG at \(url.path)"
        ])
    }
}

@MainActor
func generateBackgroundTIFF(outputPath: String) throws {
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

    try renderPNG(scale: 1.0, dpi: 72, to: png1x)
    try renderPNG(scale: 2.0, dpi: 144, to: png2x)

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

let outputPath = CommandLine.arguments[1]
try MainActor.assumeIsolated {
    try generateBackgroundTIFF(outputPath: outputPath)
}
