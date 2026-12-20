// Biblioteca AAR del plugin «RadioEmblema» (Godot Android Plugin v2).
// Salida: plugin/build/outputs/aar/RadioEmblema-<variante>.aar → se copia a addons/radioemblema/bin/.
plugins {
    id("com.android.library")
    id("org.jetbrains.kotlin.android")
}

/** Versión de Godot contra la que se compila (la aporta la plantilla Gradle en la exportación). */
val godotVersion = "4.8.0.stable"

/** Versión de AndroidX Media3 (MediaSession, notificación multimedia y pantalla de bloqueo). */
val media3Version = "1.11.1"

android {
    namespace = "es.radioemblema.android"
    compileSdk = 36

    defaultConfig {
        minSdk = 26
        consumerProguardFiles("consumer-rules.pro")
    }

    buildTypes {
        release {
            isMinifyEnabled = false
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    lint {
        abortOnError = true
        warningsAsErrors = false
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
    }
}

base {
    archivesName.set("RadioEmblema")
}

dependencies {
    // La biblioteca de Godot la aporta la plantilla de exportación: solo se compila contra ella.
    compileOnly("org.godotengine:godot:$godotVersion")
    // core 1.18+ exige compileSdk 37 y AGP 9; se mantiene 1.17 mientras la plantilla de Godot 4.8 use AGP 8.
    implementation("androidx.core:core-ktx:1.17.0")
    implementation("androidx.media:media:1.8.0")
    implementation("androidx.media3:media3-common:$media3Version")
    implementation("androidx.media3:media3-session:$media3Version")
    testImplementation("junit:junit:4.13.2")
}
