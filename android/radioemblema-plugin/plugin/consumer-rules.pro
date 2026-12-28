# Godot localiza el plugin por reflexión a partir del manifiesto y llama a los métodos @UsedByGodot por nombre.
-keep class es.radioemblema.android.RadioEmblemaPlugin { *; }
-keepclassmembers class * {
    @org.godotengine.godot.plugin.UsedByGodot <methods>;
}
