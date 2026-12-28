-keepattributes *Annotation*
-keepclassmembers class com.dx.lanvoice.MainActivity$AndroidBridge {
    @android.webkit.JavascriptInterface <methods>;
}
-keep class com.dx.lanvoice.ApkFileProvider { *; }
-keep class com.dx.lanvoice.SyncForegroundService { *; }
-keep class com.dx.lanvoice.FloatingBallService { *; }
-keep class com.dx.lanvoice.VoiceQuickTileService { *; }
