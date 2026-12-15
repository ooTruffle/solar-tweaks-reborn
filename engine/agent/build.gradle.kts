import com.github.jengelman.gradle.plugins.shadow.tasks.ShadowJar
import org.jetbrains.kotlin.gradle.tasks.KotlinCompile

plugins {
    kotlin("jvm")
    kotlin("plugin.serialization")
    id("com.github.johnrengelman.shadow")
}

dependencies {
    val asmVersion = "9.7.1"
    implementation("org.ow2.asm:asm:$asmVersion")
    implementation("org.ow2.asm:asm-tree:$asmVersion")
    implementation("org.ow2.asm:asm-analysis:$asmVersion")
    implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:1.4.1")
}

tasks {
    withType<KotlinCompile> { kotlinOptions.jvmTarget = "1.8" }
    // SolarHooks.java is transplanted into Lunar classes: keep it plain Java 8 bytecode
    // (StringBuilder concat, no invokedynamic).
    withType<JavaCompile> { options.release.set(8) }

    processResources {
        filesMatching("version.txt") { expand("version" to project.version) }
    }

    named<ShadowJar>("shadowJar") {
        archiveBaseName.set("solar-engine-modern")
        archiveClassifier.set("")
        // Genesis (Lunar's loader) ships its own ASM on the system class path, and Fabric
        // profiles may ship their own Kotlin. Relocate everything we bundle so nothing collides.
        relocate("org.objectweb.asm", "com.solartweaks.shaded.asm")
        relocate("kotlinx", "com.solartweaks.shaded.kotlinx")
        relocate("kotlin", "com.solartweaks.shaded.kotlin")
        relocate("org.intellij", "com.solartweaks.shaded.intellij")
        relocate("org.jetbrains.annotations", "com.solartweaks.shaded.jetbrains.annotations")
        exclude("META-INF/*.kotlin_module", "META-INF/versions/**", "META-INF/maven/**", "module-info.class")
        manifest {
            attributes(
                "Premain-Class" to "com.solartweaks.engine.AgentMain",
                "Main-Class" to "com.solartweaks.engine.OfflineHarness"
            )
        }
    }

    named("build") { dependsOn("shadowJar") }
}
