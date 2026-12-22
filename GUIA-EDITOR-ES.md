# UABEA · Estudio Unity (edición avanzada)

Extensión del ZIP de UABEA suministrado, para recursos de proyectos Unity propios
o autorizados. Conserva la aplicación y sus complementos originales, sus
dependencias y su licencia MIT.

## Compilar para Windows

1. Instala el SDK **.NET 8** y Visual Studio 2022 o Build Tools 2022. Selecciona
   **Desarrollo para el escritorio con C++**, MSVC v143 y el Windows SDK.
2. Extrae el ZIP completo. Abre Developer PowerShell en la carpeta que contiene
   `UABEAvalonia.sln` y ejecuta:

   ```powershell
   .\Compilar-Windows.ps1
   ```

   El script ejecuta pruebas y compila la solución completa, incluidos los
   plugins originales. Requiere conectividad para restaurar paquetes NuGet.
   También puedes abrir `UABEAvalonia.sln` en Visual Studio y compilar Release /
   Any CPU.
3. Abre `UABEAvalonia\bin\Release\net8.0\UABEAvalonia.exe`.
   Mantén la carpeta completa junto al ejecutable. No se trata de una aplicación
   adicional: el estudio está integrado en UABEA.
4. Está incluido un workflow de GitHub Actions de Windows con ejecución manual
   y pruebas antes del build.

## Abrir recursos

En UABEA, **Archivo → Abrir**. Si el contenido es un UnityFS, selecciona el archivo
serializado interno y pulsa **Información**. Los AssetIndexer se admiten solo si
contienen formatos Unity serializados o UnityFS compatibles, independientemente de
su extensión. No se admiten índices propietarios, cifrados ni otros formatos por
el solo hecho de llamarse AssetIndexer.

En la ventana **Recursos Unity** aparece el menú **Estudio Unity**.

## Funciones

| Herramienta | Uso y alcance |
|---|---|
| Visor 3D | Selecciona una malla; arrastra para girar, rueda para ampliar y Centrar vista para restablecer la cámara. Render alámbrico con proyección ortográfica. |
| Esqueleto | En el editor de huesos, pulsa Esqueleto 3D. Selecciona puntos en el visor, alterna Actual/Propuesto y pulsa Seleccionar hueso para elegirlo. |
| Editor inteligente | Instrucciones locales en español, una o varias operaciones separadas por punto y coma. |
| Edición múltiple | Selecciona uno o varios huesos con Ctrl/clic en la lista, revisa los valores por hueso, aplica el conjunto. Máximo 500 por operación. |
| Texturas | Selecciona uno o más Texture2D en la tabla de recursos y abre Editor de texturas (selección). Usa las opciones originales para exportar, cargar, editar y reemplazar imágenes PNG/TGA. La ventana de edición añade una vista previa de la original y la imagen cargada. |
| Materiales | Cambia valores float y colores RGBA de propiedades guardadas; previsualiza y aplica. El color de muestra no reproduce el shader completo. |
| Animaciones | Examina las curvas float y las curvas vectoriales de posición, escala y Euler que están serializadas sin compresión. Cambia el valor de una clave y previsualiza el gráfico; Reproducir curva recorre el tiempo usando interpolación lineal aproximada. |
| Historial | Deshacer y rehacer cambios de huesos, materiales y animaciones del nuevo estudio. También se registran las texturas editadas por el acceso del estudio cuando caben en el límite de memoria. |
| Copia de seguridad | Copia el archivo original que está en disco a un nombre nuevo sin sobrescribir; abre la copia o vuelve a ella desde UABEA cuando la necesites. Los cambios no guardados no se incluyen. |
| Comparar | Compara dos archivos por sus bytes, tamaño, SHA-256 y primer desplazamiento distinto; también permite comparar dos recursos seleccionados en la tabla. |
| Exportar | OBJ o glTF 2.0 con posiciones e índices triangulados, sin depender de programas adicionales. |
| Interfaz | Menús principales, controles del estudio y etiquetas de los diálogos originales en español. Los mensajes internos de algunas herramientas originales siguen estando en inglés. |

### Huesos e instrucciones

Se identifican los Transform realmente referenciados por `SkinnedMeshRenderer.m_Bones`.
Se distinguen por nombre de GameObject, archivo y Path ID. Las dependencias externas
al bundle, transformaciones big-endian, jerarquías inválidas y recursos que no se
pueden serializar de forma segura se omiten. Las referencias no resueltas se cuentan.

Elige los huesos, escribe una frase y pulsa **Previsualizar**. Se muestran valores
originales, actuales y propuestos. La comparación numérica de la tabla corresponde
al primer hueso; para grupos aparece la lista de valores de cada miembro.
El visor esquelético calcula las posiciones a través de la jerarquía Transform,
incluidas propuestas de los huesos padres. No deforma la malla ni reproduce skinning.

| Ejemplo | Efecto |
|---|---|
| mueve en el eje Y 0,2 unidades | Suma 0,2 a la posición local Y |
| fija la posición X a 1 | Posición absoluta local |
| gira alrededor del eje Z 15 grados | Gira en el eje propio del hueso |
| rota X -45 grados | Giro relativo |
| escala uniformemente por 1,2 | Multiplica los tres ejes |
| fija la escala Y a 1 | Establece escala local |
| mueve X 0,2; gira Z 15 grados; escala XYZ por 1,1 | Ejecuta una secuencia de operaciones |

El intérprete es determinista y no utiliza un servicio externo de IA. Comprende
variantes españolas y cadenas de hasta diez operaciones, con números con coma
o punto decimal. Una frase desconocida o un grupo con una instrucción inválida
no se aplica. Los ejes y escalas son locales; los giros se guardan como cuaterniones.

**Previsualizar restauración** recupera la primera pose detectada durante esa
ventana de recursos; luego pulsa Aplicar. El historial conserva las acciones
recientes en memoria, no después de cerrar el archivo. Si otro editor cambió
el mismo recurso, se impide que un Deshacer/Rehacer obsoleto sobrescriba esos
cambios. Los cambios de otros plugins abiertos fuera del menú del estudio
no están garantizados en el historial.

### Compatibilidad de mallas y animaciones

El visor y exportador de mallas admite un subconjunto concreto de Unity 2019+:
posiciones XYZ Float32, datos inline de un solo stream, canales con stride
verificable e índices de triángulos de 16 o 32 bits. No habilita mallas comprimidas,
streams externos/múltiples o formatos que no se pueden identificar con seguridad.
Las mallas grandes pueden dibujarse con una muestra de triángulos, pero se exporta
toda la geometría admitida. La exportación convierte la geometría al sistema de
coordenadas de mano derecha (invierte Z y el orden de los triángulos).
No exporta normales, UV, colores de vértice, materiales, texturas, pesos, rig
ni animaciones.

El editor de animaciones solo cambia claves float/vectoriales existentes que
pueden deserializarse y reserializarse exactamente. No interpreta animaciones
comprimidas, clips humanoides, curvas quaternion completas ni su representación
de ejecución. Algunos clips tienen curvas independientes de los datos usados
en tiempo de ejecución; comprueba el resultado en tu proyecto Unity. La vista
es un gráfico temporal de valores, no una reproducción 3D del personaje.

## Guardar, respaldar y verificar

En los editores nuevos una vista previa no modifica los recursos hasta **Aplicar**.
Para archivos serializados, cierra el editor y usa **Archivo → Guardar como**
en Recursos Unity. Para UnityFS, cierra el editor y usa **Archivo → Guardar**
en Recursos Unity; cierra esa ventana y guarda la copia del bundle desde
**Archivo → Guardar como** en la ventana principal. Si necesitas compresión,
reabre el bundle guardado y usa la herramienta original **Archivo → Comprimir**.
No se garantiza que la compresión sea idéntica byte a byte.

Realiza una copia de seguridad antes de editar. Después de guardar, reabre
tu copia y revisa los cambios en el editor y en el proyecto Unity original.

## Pruebas y verificación

Ejecuta las pruebas independientes del intérprete de huesos y exportación:

```powershell
dotnet run --project Tests/BoneEditorTests/BoneEditorTests.csproj -c Release
```

Incluyen movimientos relativos y absolutos, cuaterniones, escala, rechazo de
entradas ambiguas, secuencias atómicas y exportación de una malla triangular de
prueba a OBJ/glTF. También se comprobó estáticamente XML de las ventanas y su
vinculación con los controles.

**Estado de validación:** el entorno donde se preparó el ZIP no tiene .NET SDK,
Windows ni recursos Unity de ejemplo. No se ejecutó la compilación C#, las
pruebas .NET ni el visor en Windows. La compatibilidad debe verificarse con
los archivos de tu proyecto y el script incluido.

La comprobación estática de esta entrega confirmó 34 vistas AXAML XML válidas,
20 casos de expresiones regulares equivalentes en Python y conservación de
los 281 archivos de la edición anterior, con 12 archivos adicionales.
