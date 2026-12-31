// SPDX-License-Identifier: GPL-3.0-or-later
package org.openksp.nativeplayer;

import android.app.Activity;
import android.app.Instrumentation;
import android.os.Bundle;
import android.util.Log;
import java.io.*;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.Arrays;

/** Explicit ADB import in the app's own storage namespace. Never invoked by a normal game launch. */
public final class ImportData extends Instrumentation {
    private int count;
    private long total;

    @Override public void onCreate(Bundle arguments) {
        super.onCreate(arguments);
        start();
    }

    @Override public void onStart() {
        Bundle result = new Bundle();
        try {
            File parent = getTargetContext().getExternalFilesDir(null);
            if (parent == null) throw new IOException("External files unavailable");
            File source = new File(getTargetContext().getFilesDir(), "KSP.import");
            File stage = new File(parent, "KSP.import");
            File dest = new File(parent, "KSP");
            if (!source.isDirectory() || dest.exists() || stage.exists())
                throw new IOException("Missing private import or destination already in use");
            copy(source, stage);
            if (count != 3384 || total != 5050973334L || !stage.canWrite() || !stage.canExecute())
                throw new IOException("Unexpected import size or permissions");
            if (dest.exists() || !stage.renameTo(dest)) throw new IOException("Cannot publish " + dest);
            result.putString("stream", "Verified "+count+" files, "+total+" bytes in "+dest+"\n");
            finish(Activity.RESULT_OK,result);
        } catch (Exception e) {
            Log.e("OpenKSP.Import","Import failed",e);
            result.putString("stream",e.toString()+"\n");
            finish(Activity.RESULT_CANCELED,result);
        }
    }

    private void copy(File source, File dest) throws Exception {
        if (Files.isSymbolicLink(source.toPath())) throw new IOException("Link in source");
        if (source.isDirectory()) {
            if (!dest.mkdir()) throw new IOException("Cannot create "+dest);
            File[] files=source.listFiles();
            if (files==null) throw new IOException("Cannot read "+source);
            for (File child:files) copy(child,new File(dest,child.getName()));
            return;
        }
        if (!source.isFile() || !dest.createNewFile()) throw new IOException("Unexpected file "+source);
        MessageDigest digest=MessageDigest.getInstance("SHA-256");
        try (InputStream in=new FileInputStream(source); OutputStream out=new FileOutputStream(dest)) {
            for(int n; (n=in.read(buffer))!=-1;) {
                out.write(buffer,0,n);
                digest.update(buffer,0,n);
                total+=n;
            }
        }
        byte[] expected=digest.digest();
        try(InputStream verify=new FileInputStream(dest)) {
            for(int n; (n=verify.read(buffer))!=-1;) digest.update(buffer,0,n);
        }
        if(!Arrays.equals(expected,digest.digest())) throw new IOException("Copy mismatch in "+dest);
        if(++count%500==0) Log.i("OpenKSP.Import",count+" files, "+total+" bytes");
    }
    private final byte[] buffer=new byte[512*1024];
}
