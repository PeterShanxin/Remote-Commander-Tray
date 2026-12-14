// Renders tools/readme-hero.html into the animated README heroes:
// docs/assets/hero.gif (English) and docs/assets/hero.zh-CN.gif (Chinese).
// Needs Windows (Segoe UI, Microsoft YaHei UI), Microsoft Edge, ffmpeg on PATH
// and the playwright npm package (for example `npm install --no-save playwright`
// in the repository root). Run from the repository root:
//   node tools/generate-readme-hero.cjs
const { execFileSync } = require("node:child_process");
const { mkdirSync, mkdtempSync, rmSync } = require("node:fs");
const { tmpdir } = require("node:os");
const { dirname, join, resolve } = require("node:path");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");

const FPS = 20;
const SECONDS = 20;
const source = pathToFileURL(resolve("tools/readme-hero.html")).href;
const targets = [
  { lang: "en", out: "docs/assets/hero.gif" },
  { lang: "zh", out: "docs/assets/hero.zh-CN.gif" },
];

(async () => {
  const browser = await chromium.launch({ channel: process.env.HERO_BROWSER_CHANNEL || "msedge" });
  try {
    for (const { lang, out } of targets) {
      const frames = mkdtempSync(join(tmpdir(), "rct-hero-"));
      try {
        const page = await browser.newPage({ viewport: { width: 1040, height: 520 }, deviceScaleFactor: 1 });
        await page.goto(`${source}?lang=${lang}`);
        await page.evaluate(() => document.fonts.ready);
        for (let i = 0; i < FPS * SECONDS; i++) {
          await page.evaluate((t) => window.render(t), i / FPS);
          await page.screenshot({ path: join(frames, `f${String(i).padStart(4, "0")}.png`) });
        }
        await page.close();
        mkdirSync(dirname(out), { recursive: true });
        execFileSync("ffmpeg", [
          "-y", "-v", "error", "-framerate", String(FPS), "-i", join(frames, "f%04d.png"),
          "-filter_complex",
          "split[a][b];[a]palettegen=max_colors=192:stats_mode=full[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle",
          "-loop", "0", out,
        ], { stdio: "inherit" });
        console.log(`wrote ${out}`);
      } finally {
        rmSync(frames, { recursive: true, force: true });
      }
    }
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
