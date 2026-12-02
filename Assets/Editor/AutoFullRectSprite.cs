using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Empêche Unity de rogner les images importées dans Assets/Resources/Images :
/// - nouvelles images : Sprite en mode Single, maillage FullRect (le sprite = toute l'image).
/// - menu "Tools/Sprites/Enlever le rognage" : convertit les images existantes en mode
///   Multiple (découpées / rognées) vers le mode Single, en réécrivant les références
///   des ScriptableObjects, scènes et prefabs pour qu'elles ne cassent pas.
/// </summary>
public class AutoFullRectSprite : AssetPostprocessor
{
    const string ImagesFolder = "Assets/Resources/Images/";

    // fileID d'un sprite en mode Single (toujours le même dans Unity).
    const long SingleSpriteFileId = 21300000;

    void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith(ImagesFolder))
            return;

        TextureImporter importer = (TextureImporter)assetImporter;

        importer.textureType = TextureImporterType.Sprite;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 8192;
        importer.textureCompression = TextureImporterCompression.Uncompressed;

        // Nouvelle image : mode Single => pas de découpage automatique, sprite = image entière.
        // (Les images déjà en Multiple sont converties par le menu, qui corrige aussi les références.)
        if (importer.importSettingsMissing)
            importer.spriteImportMode = SpriteImportMode.Single;

        TextureImporterSettings settings = new TextureImporterSettings();
        importer.ReadTextureSettings(settings);
        settings.spriteMeshType = SpriteMeshType.FullRect;
        settings.spriteExtrude = 0;
        importer.SetTextureSettings(settings);
    }

    [MenuItem("Tools/Sprites/Enlever le rognage")]
    static void RemoveCropOnExistingImages()
    {
        // 1. Repérer les images en mode Multiple et leurs IDs de sous-sprites.
        var subSpriteIds = new Dictionary<string, HashSet<long>>(); // guid -> fileIDs
        var importers = new List<TextureImporter>();

        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { ImagesFolder.TrimEnd('/') }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer))
                continue;
            if (importer.spriteImportMode != SpriteImportMode.Multiple)
                continue;

            var ids = new HashSet<long>();
            foreach (Object obj in AssetDatabase.LoadAllAssetRepresentationsAtPath(path))
            {
                if (obj is Sprite && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long fileId))
                    ids.Add(fileId);
            }

            subSpriteIds[guid] = ids;
            importers.Add(importer);
        }

        if (importers.Count == 0)
        {
            EditorUtility.DisplayDialog("Sprites", "Aucune image rognée / en mode Multiple trouvée.", "OK");
            return;
        }

        if (!EditorUtility.DisplayDialog("Sprites",
                $"{importers.Count} image(s) vont passer en mode Single (image entière, sans rognage).\n" +
                "Les références dans les assets, scènes et prefabs seront mises à jour.\n\n" +
                "Pensez à committer avant. Continuer ?",
                "Continuer", "Annuler"))
            return;

        // 2. Réécrire les références (sérialisation texte) : ancien sous-sprite -> sprite Single.
        AssetDatabase.SaveAssets();
        var refRegex = new Regex(@"fileID: (-?\d+), guid: ([0-9a-f]{32})");
        int changedFiles = 0;
        string[] extensions = { "*.asset", "*.unity", "*.prefab", "*.mat", "*.anim", "*.controller" };

        foreach (string ext in extensions)
        {
            foreach (string file in Directory.GetFiles("Assets", ext, SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(file);
                if (!text.StartsWith("%YAML"))
                    continue; // asset binaire

                string updated = refRegex.Replace(text, m =>
                {
                    string guid = m.Groups[2].Value;
                    if (subSpriteIds.TryGetValue(guid, out var ids) &&
                        long.TryParse(m.Groups[1].Value, out long fileId) && ids.Contains(fileId))
                        return $"fileID: {SingleSpriteFileId}, guid: {guid}";
                    return m.Value;
                });

                if (updated != text)
                {
                    File.WriteAllText(file, updated);
                    changedFiles++;
                }
            }
        }

        // 3. Passer les images en mode Single + FullRect et réimporter.
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (TextureImporter importer in importers)
            {
                importer.spriteImportMode = SpriteImportMode.Single;
                TextureImporterSettings settings = new TextureImporterSettings();
                importer.ReadTextureSettings(settings);
                settings.spriteMeshType = SpriteMeshType.FullRect;
                settings.spriteExtrude = 0;
                importer.SetTextureSettings(settings);
                importer.SaveAndReimport();
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
        }

        AssetDatabase.Refresh();
        Debug.Log($"[AutoFullRectSprite] {importers.Count} image(s) passée(s) en Single, {changedFiles} fichier(s) de références mis à jour.");
    }
}
