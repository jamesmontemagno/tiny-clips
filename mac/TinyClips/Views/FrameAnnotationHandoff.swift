import AppKit

/// Opens one still frame in the screenshot editor as an unsaved video frame. The video trimmer,
/// the GIF editor and Studio all open their Annotate This Frame this way, so the editor saves to
/// the screenshot folder, records the save, and removes its temporary PNG the same way for each.
@MainActor
final class FrameAnnotationHandoff: ObservableObject {
    static let failureMessage = "Could not open the frame. Try Annotate This Frame again."

    /// Whether a frame from this owner is open in the screenshot editor, or on its way there.
    @Published private(set) var isOpen = false
    private let registry: ScreenshotEditorRegistry
    private var requestID: UUID?
    private var frameID: UUID?
    private var onReturn: ((String?) -> Void)?

    init(registry: ScreenshotEditorRegistry = .shared) {
        self.registry = registry
    }

    /// Writes `image` to a temporary PNG that the screenshot editor removes when it closes.
    nonisolated static func makeLease(_ image: CGImage) throws -> ScreenshotTemporaryFileLease {
        let lease = try TinyClipsTemporaryFiles.makeScreenshotLease(fileExtension: "png", root: TinyClipsTemporaryFiles.directoryURL)
        do {
            let options = ScreenshotEncodingOptions(format: .png, quality: 1, brandingEnabled: false)
            _ = try ScreenshotCapture.saveImage(image, to: lease.url, options: options)
            return lease
        } catch {
            lease.discard()
            throw error
        }
    }

    /// Presents `image` the way the video trimmer presents its frames. `onFailure` and `onClose`
    /// run on the next main run loop turn, after the temporary PNG has been released.
    @discardableResult
    static func present(
        _ image: ScreenshotTemporaryFileLease,
        registry: ScreenshotEditorRegistry,
        onPresented: @escaping () -> Void,
        onFailure: @escaping () -> Void,
        onClose: @escaping () -> Void
    ) -> UUID {
        let suggested = SaveService.shared.outputDirectoryURL(for: .screenshot).appendingPathComponent("Video frame.png")
        return registry.present(
            imageURL: image.url, initialSaveURL: suggested, deleteSourceAfterSave: true, isVideoFrame: true,
            onSaved: { SaveService.shared.handleSavedFile(url: $0, type: .screenshot) },
            onPresentationFailure: {
                image.discard()
                DispatchQueue.main.async { onFailure() }
            },
            onPresentationSuccess: onPresented
        ) { _ in
            image.discard()
            // The registry completes on native windowWillClose, not on Save or a dismissed prompt.
            DispatchQueue.main.async { onClose() }
        }
    }

    /// Opens `image` for annotation. `onReturn` runs once on the main actor: with nil after the
    /// screenshot editor has closed, or with a message when the frame could not be opened. While a
    /// frame is open another is not started.
    func open(_ image: CGImage, onReturn: @escaping (String?) -> Void) {
        guard !isOpen else { return }
        let lease: ScreenshotTemporaryFileLease
        do {
            lease = try Self.makeLease(image)
        } catch {
            onReturn(Self.failureMessage)
            return
        }
        open(lease, onReturn: onReturn)
    }

    /// Opens a PNG that is already written. The lease is the screenshot editor's from here on.
    func open(_ lease: ScreenshotTemporaryFileLease, onReturn: @escaping (String?) -> Void) {
        guard !isOpen else {
            lease.discard()
            return
        }
        let id = UUID()
        requestID = id
        isOpen = true
        self.onReturn = onReturn
        frameID = Self.present(
            lease, registry: registry,
            onPresented: {},
            onFailure: { [weak self] in self?.finish(id, error: Self.failureMessage) },
            onClose: { [weak self] in self?.finish(id, error: nil) }
        )
    }

    /// Brings the open frame's editor forward. Returns false when no frame is open.
    @discardableResult
    func focus() -> Bool {
        guard isOpen, let frameID, let lifecycle = registry.session(for: frameID)?.lifecycle,
              !lifecycle.isFinishing, let window = lifecycle.window else { return false }
        WindowPresenter.shared.present(window)
        return true
    }

    /// The owner is closing. The screenshot editor stays open on its own, and nothing is brought
    /// back when it closes.
    func detach() {
        requestID = nil
        frameID = nil
        onReturn = nil
        isOpen = false
    }

    private func finish(_ id: UUID, error: String?) {
        guard requestID == id else { return }
        requestID = nil
        frameID = nil
        let callback = onReturn
        onReturn = nil
        isOpen = false
        callback?(error)
    }
}
