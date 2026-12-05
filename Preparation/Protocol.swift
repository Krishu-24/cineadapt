import Foundation

@objc(PreparationProtocol) protocol PreparationProtocol {
    @objc(prepare:output:reply:)
    func prepare(_ input: FileHandle, output: FileHandle, reply: @escaping (String?, Int, Int) -> Void)
}
