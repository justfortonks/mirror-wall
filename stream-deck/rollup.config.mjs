import commonjs from "@rollup/plugin-commonjs";
import nodeResolve from "@rollup/plugin-node-resolve";
import typescript from "@rollup/plugin-typescript";
import { readFileSync } from "node:fs";

export default {
  input: "src/plugin.ts",
  output: {
    file: "com.justfortonks.mirrorwall.sdPlugin/bin/plugin.mjs",
    format: "es",
  },
  plugins: [
    typescript(),
    nodeResolve({ exportConditions: ["node"], preferBuiltins: true }),
    commonjs(),
    {
      name: "mirror-wall-license",
      generateBundle() {
        this.emitFile({
          type: "asset",
          fileName: "LICENSE.txt",
          source: readFileSync(new URL("../LICENSE", import.meta.url), "utf8"),
        });
      },
    },
  ],
};
