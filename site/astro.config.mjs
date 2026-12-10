// @ts-check
import { defineConfig } from "astro/config";
import starlight from "@astrojs/starlight";

// SITE_URL and SITE_BASE let the same build run at a domain root or under a path
// (for example GitHub Pages at https://<user>.github.io/AcidBoy/ uses SITE_BASE=/AcidBoy).
export default defineConfig({
  site: process.env.SITE_URL ?? "https://github.com/tavobarrientos/AcidBoy",
  base: process.env.SITE_BASE ?? "/",
  integrations: [
    starlight({
      title: "AcidBoy",
      description: "A Game Boy, Game Boy Color and Super Game Boy emulator, with online play built in.",
      logo: { src: "./src/assets/logo.png", alt: "AcidBoy" },
      favicon: "/media/logo.png",
      social: [{ icon: "github", label: "GitHub", href: "https://github.com/tavobarrientos/AcidBoy" }],
      customCss: ["./src/styles/docs.css"],
      components: { Footer: "./src/components/DocsFooter.astro" },
      head: [
        { tag: "link", attrs: { rel: "preconnect", href: "https://fonts.googleapis.com" } },
        { tag: "link", attrs: { rel: "preconnect", href: "https://fonts.gstatic.com", crossorigin: true } },
        {
          tag: "link",
          attrs: {
            rel: "stylesheet",
            href: "https://fonts.googleapis.com/css2?family=Lexend:wght@500;600;800&family=Open+Sans:wght@400;600;700&display=swap",
          },
        },
      ],
      sidebar: [
        {
          label: "Start here",
          items: [
            { label: "Overview", slug: "docs" },
            { label: "Getting started", slug: "docs/getting-started" },
            { label: "Troubleshooting", slug: "docs/troubleshooting" },
          ],
        },
        {
          label: "Emulator",
          items: [
            { label: "Desktop app", slug: "docs/emulator/desktop-app" },
            { label: "SteamOS and Steam Deck", slug: "docs/emulator/steamos" },
            { label: "Mobile app", slug: "docs/emulator/mobile-app" },
            { label: "Mobile skins", slug: "docs/emulator/mobile-skins" },
            { label: "Save states", slug: "docs/emulator/save-states" },
            { label: "Link cable", slug: "docs/emulator/link-cable" },
            { label: "AcidBoy Online", slug: "docs/emulator/online-client" },
            { label: "Win detection", slug: "docs/emulator/win-detection" },
            { label: "Core", slug: "docs/emulator/core" },
            { label: "Game Boy Advance core", slug: "docs/emulator/gba-core" },
          ],
        },
        {
          label: "Game server",
          items: [
            { label: "Overview", slug: "docs/server/overview" },
            { label: "Authentication", slug: "docs/server/authentication" },
            { label: "REST API", slug: "docs/server/api" },
            { label: "Lobby hub", slug: "docs/server/lobby-hub" },
            { label: "Link relay", slug: "docs/server/relay" },
            { label: "Data model", slug: "docs/server/data-model" },
            { label: "Running your own server", slug: "docs/server/self-hosting" },
          ],
        },
        {
          label: "Admin",
          items: [
            { label: "Admin dashboard", slug: "docs/admin/dashboard" },
            { label: "Dashboard pages", slug: "docs/admin/pages" },
            { label: "Moderation", slug: "docs/admin/moderation" },
            { label: "How it's built", slug: "docs/admin/implementation" },
          ],
        },
        {
          label: "Contributing",
          items: [{ label: "Development", slug: "docs/development" }],
        },
      ],
    }),
  ],
});
