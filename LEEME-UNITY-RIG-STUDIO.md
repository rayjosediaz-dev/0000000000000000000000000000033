# Unity Rig Studio Pro para Windows
Aplicación separada basada en el código abierto UABEA y en el editor Studio anterior. Se conserva la licencia original y los complementos. No se incluyen archivos de modelos, datos de personajes, bundles ni JSON del usuario.

## Interfaz Pro
Editor oscuro de tres paneles: explorador, visor interactivo e inspector. La vista central alterna el esqueleto actual y propuesto manteniendo el mismo encuadre. Los menús originales de recursos, mallas, texturas, materiales y animaciones siguen disponibles al volver a Recursos.

**Padre UMA:** elige un hueso padre del mismo modelo en el inspector. La selección se aplica a las modificaciones posteriores de ese modelo durante la sesión del editor; por defecto se conserva el padre actual. No hay identificadores fijos incorporados. Se muestran los valores original, actual y propuesto. Las coordenadas locales se conservan al cambiar solo el padre, de modo que la posición global puede cambiar. Se rechazan padres inexistentes, ciclos, cambios no verificables y serializaciones incompatibles antes de habilitar Aplicar. Restaurar original incluye el padre guardado al detectar el hueso. La previsualización nunca escribe el archivo.

## Novedades
- Detección automática al mostrar la ventana de recursos y al abrir el editor de huesos.
- Dos esquemas de esqueletos compatibles: recursos Unity Transform referenciados por SkinnedMeshRenderer, y registros UMA inline con poses locales, identidad y jerarquía.
- Lista agrupada por modelo, buscador, contador de huesos editables/solo lectura y diagnósticos.
- Previsualización numérica y esqueleto 3D esquemático; no simula deformación de mallas UMA.
- Instrucciones en español para el hueso seleccionado, comparación y restauración, historial compartido.
- Edición agrupada por recurso serializado. No se cambian los nombres, identidades, otros campos, tamaño serializado ni dependencias de manera intencional. Antes de escribir se verifica la equivalencia byte a byte de una serialización de prueba, la identidad de los registros y la ausencia de modificaciones posteriores a la vista previa.
- Se mantienen el visor de mallas, exportación OBJ/glTF, edición de texturas, materiales y animaciones, funciones originales de UABEA, copias de seguridad y comparación de archivos.

## Uso
1. Trabaja sobre copias de recursos Unity propios o con autorización.
2. Abre la aplicación y selecciona Archivo → Abrir. Los bundles UnityFS compatibles aparecen en la lista; selecciona el recurso serializado y pulsa Información.
3. En la ventana de recursos aparece la cuenta de huesos detectados. Pulsa Abrir editor de huesos.
4. Selecciona un modelo y un hueso, y escribe una instrucción. Ejemplos sobre un esqueleto de prueba propio: `mueve en el eje Y 0,2 unidades`, `gira alrededor del eje Z 15 grados`, `escala uniformemente por 1,2`.
5. Previsualiza, revisa los valores y el esqueleto. Pulsa Aplicar al recurso solo si el resultado es correcto.
6. Para conservar el original, guarda una copia con Archivo → Guardar como. Si es un bundle, guarda los recursos internos, vuelve a la ventana del bundle y usa Guardar como. El formato de salida es el formato compatible gestionado por UABEA; la compresión y los bytes del contenedor pueden diferir del original.
7. Si un modelo aparece como solo lectura, no se fuerza la modificación. La aplicación no interpreta formatos privados, datos cifrados ni estructuras sin información de tipos válida. Se recomienda usar un proyecto de prueba propio con type trees disponibles.

## Compilar
El ZIP contiene código fuente, no un ejecutable precompilado. Requiere Visual Studio 2022 o Build Tools (C++ para plugins nativos, MSBuild, SDK de Windows), y SDK .NET 8.
- En PowerShell, desde la raíz del proyecto, ejecuta `./Compilar-Windows.ps1`.
- La compilación ejecuta primero las pruebas y genera la carpeta `UABEAvalonia/bin/Release/net8.0`. No separes el ejecutable UABEAvalonia.exe de sus archivos y complementos.
- En GitHub, sube el contenido de la carpeta Unity-Rig-Studio, incluyendo la carpeta oculta .github. Ve a Actions → Compilar Unity Rig Studio Pro Windows → Run workflow. El flujo funciona también en push a main o master. Descarga el artefacto unity-rig-studio-pro-windows cuando la ejecución termine correctamente.

## Verificación
Esta versión conserva las pruebas anteriores y añade pruebas de jerarquía UMA con datos inventados: raíz externa, transformaciones encadenadas, propagación de vista previa, ciclos e identidades duplicadas, así como cambios de padre con validación global, referencias inválidas, y restauración de padres de raíz externos comprobados. En el entorno de entrega no hay SDK .NET ni Windows, por lo que no se ha compilado ni ejecutado esta revisión. Debe verificarse en GitHub Actions o Windows y probarse con un bundle de ensayo propio antes de utilizarse con recursos importantes. La compatibilidad de una estructura JSON observada no demuestra que cada archivo binario sea editable.
