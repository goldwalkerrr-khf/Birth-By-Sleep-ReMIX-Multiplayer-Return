// Decompiles the functions containing each hex address listed in args[0]; writes C to args[1].
import ghidra.app.decompiler.*;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.listing.Function;
import java.io.*;
import java.nio.file.*;
import java.util.*;

public class DecompileList extends GhidraScript {
    @Override
    public void run() throws Exception {
        String[] args = getScriptArgs();
        List<String> lines = Files.readAllLines(Paths.get(args[0]));
        DecompInterface ifc = new DecompInterface();
        DecompileOptions opts = new DecompileOptions();
        ifc.setOptions(opts);
        ifc.openProgram(currentProgram);
        Set<Address> done = new HashSet<>();
        try (PrintWriter out = new PrintWriter(new FileWriter(args[1]))) {
            for (String line : lines) {
                line = line.trim();
                if (line.isEmpty() || line.startsWith("#")) continue;
                Address a = toAddr(Long.parseLong(line.split("\\s+")[0], 16));
                Function f = getFunctionContaining(a);
                if (f == null) {
                    disassemble(a);
                    f = createFunction(a, null);
                }
                if (f == null) { out.println("// no function at " + a + "\n"); continue; }
                if (!done.add(f.getEntryPoint())) continue;
                DecompileResults r = ifc.decompileFunction(f, 120, monitor);
                out.println("// ===== " + f.getName() + " @ " + f.getEntryPoint() + " =====");
                if (r != null && r.decompileCompleted()) out.println(r.getDecompiledFunction().getC());
                else out.println("// decompile failed: " + (r == null ? "null" : r.getErrorMessage()));
                out.println();
            }
        }
        ifc.dispose();
        println("DecompileList: wrote " + done.size() + " functions to " + args[1]);
    }
}
