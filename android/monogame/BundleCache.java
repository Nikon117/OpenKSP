// SPDX-License-Identifier: GPL-3.0-or-later
package org.openksp.monogame;

import android.content.res.AssetManager;
import android.util.Log;
import org.json.JSONObject;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.MessageDigest;
import java.util.Iterator;

// Ready before Unity registers its icalls. Each local conversion is optional
// and only matches one exact version of a file supplied in the user's GameData.
final class BundleCache {
    private static final String TAG = "OpenKSP.Bundles";
    private static String digest(InputStream input, OutputStream output) throws Exception {
        MessageDigest hash = MessageDigest.getInstance("SHA-256");
        try (InputStream in = input) {
            byte[] block = new byte[32768];
            int n;
            while ((n = in.read(block)) != -1) {
                hash.update(block, 0, n);
                if (output != null) output.write(block, 0, n);
            }
        }
        StringBuilder hex = new StringBuilder();
        for (byte b : hash.digest()) hex.append(Integer.toHexString(256 + (b & 255)).substring(1));
        return hex.toString();
    }

    private static File fromGame(File root, String relative) throws IOException {
        File file = new File(root, relative).getCanonicalFile();
        if (!file.getPath().startsWith(new File(root, "GameData").getCanonicalPath() + "/"))
            throw new IOException("Not in GameData " + relative);
        return file;
    }

    private static boolean matches(File file, String expected) throws Exception {
        return file.isFile() && digest(new FileInputStream(file), null).equalsIgnoreCase(expected);
    }

    private static void install(AssetManager assets, File game, File dir, String key, JSONObject row,
                                StringBuilder routes) throws Exception {
        File request = fromGame(game, key);
        if (!request.exists()) return;
        File source = fromGame(game, row.getString("source"));
        if (!matches(request, row.getString("original")) ||
                (!source.equals(request) && !matches(source, row.getString("sourceSHA256")))) {
            Log.w(TAG, "Different source, passing original through " + key);
            return;
        }
        String sha = row.getString("android");
        if (!sha.matches("[A-Fa-f0-9]{64}")) throw new IOException("Invalid cache entry");
        Files.createDirectories(dir.toPath());
        File target = new File(dir, sha + ".bundle");
        if (!matches(target, sha)) {
            Path temp = Files.createTempFile(dir.toPath(), "bundle-", ".tmp");
            try {
                try (OutputStream out = Files.newOutputStream(temp)) {
                    if (!digest(assets.open("openksp/" + sha + ".bundle"), out).equalsIgnoreCase(sha))
                        throw new IOException("Android bundle digest mismatch");
                }
                Files.move(temp, target.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
            } finally {
                Files.deleteIfExists(temp);
            }
        }
        routes.append(request.getPath()).append('\t').append(target.getCanonicalPath()).append('\n');
        Log.i(TAG, "Verified " + key + " -> " + sha);
    }

    static String prepare(AssetManager assets, File files) {
        StringBuilder routes = new StringBuilder();
        try (ByteArrayOutputStream data = new ByteArrayOutputStream()) {
            digest(assets.open("openksp/bundles.json"), data);
            JSONObject entries = new JSONObject(new String(data.toByteArray(), StandardCharsets.UTF_8));
            for (Iterator<String> keys = entries.keys(); keys.hasNext();) {
                String key = keys.next();
                try {
                    install(assets, new File(files, "KSP"), new File(files, "AndroidBundles"),
                            key, entries.getJSONObject(key), routes);
                } catch (Exception e) {
                    Log.e(TAG, "Cannot prepare " + key, e);
                }
            }
        } catch (Exception e) {
            Log.e(TAG, "Cannot read compatibility data", e);
        }
        return routes.toString();
    }
}
