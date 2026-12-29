# Temas base (.tres)

Recursos `Theme` de Godot generados con `GodotThemeFactory.Build` a partir de las paletas predefinidas:

| Archivo | Tema |
|---------|------|
| `tema_claro.tres` | Claro |
| `tema_oscuro.tres` | Oscuro |
| `tema_noche_oled.tres` | Noche OLED (fondo #000000) |
| `tema_personalizado_base.tres` | Punto de partida del tema personalizado |

La aplicación **no** carga estos archivos: construye el tema en tiempo de ejecución desde la paleta activa, para que el modo personalizado y el cambio en caliente funcionen sin recargar escenas. Sirven para previsualizar los temas en el editor de Godot (asignándolos a un `Control`) o como base para diseñar escenas nuevas. Si cambias `GodotThemeFactory`, vuelve a generarlos (ver `docs/MANUAL_UI.md`).
