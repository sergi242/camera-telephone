// swift-tools-version: 5.9
// Projet xtool (compilation depuis Windows). GitHub utilise project.yml avec les mêmes sources.
import PackageDescription

let package = Package(
    name: "CameraTelephone",
    platforms: [.iOS(.v16)],
    products: [.library(name: "CameraTelephone", targets: ["CameraTelephone"])],
    targets: [.target(name: "CameraTelephone")]
)
