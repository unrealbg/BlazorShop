/** @type {import('tailwindcss').Config} */
module.exports = {
  content: [
    "./**/*.razor",
    "./**/*.cshtml",
    "./**/*.html",
    "./**/*.cs",
    "../BlazorShop.Storefront/**/*.razor",
    "../BlazorShop.Storefront/**/*.cs",
    "../BlazorShop.Web.Shared/**/*.razor",
    "../BlazorShop.Web.Shared/**/*.cs"
  ],
  theme: {
    extend: {
      fontFamily: {
        sans: ["Inter", "ui-sans-serif", "system-ui"],
        "obs-sans": "var(--obs-font-sans)",
        "obs-mono": "var(--obs-font-mono)"
      },
      borderRadius: {
        "obs-sm": "var(--obs-radius-sm)",
        "obs-md": "var(--obs-radius-md)",
        "obs-lg": "var(--obs-radius-lg)"
      },
      boxShadow: {
        "obs-card": "var(--obs-shadow-card)",
        "obs-elevated": "var(--obs-shadow-elevated)"
      },
      colors: {
        // Bright Boutique tokens; values live in wwwroot/css/obsidian-tokens.css
        obs: {
          chrome: {
            DEFAULT: "var(--obs-chrome-bg)",
            surface: "var(--obs-chrome-surface)",
            hover: "var(--obs-chrome-hover)",
            border: "var(--obs-chrome-border)",
            "border-strong": "var(--obs-chrome-border-strong)",
            ink: "var(--obs-chrome-ink)",
            muted: "var(--obs-chrome-muted)",
            accent: "var(--obs-chrome-accent)"
          },
          brand: {
            DEFAULT: "var(--obs-brand)",
            hover: "var(--obs-brand-hover)",
            soft: "var(--obs-brand-soft)",
            ink: "var(--obs-brand-ink)",
            on: "var(--obs-on-brand)"
          },
          primary: { DEFAULT: "var(--obs-primary)", hover: "var(--obs-primary-hover)" },
          canvas: "var(--obs-canvas)",
          surface: { DEFAULT: "var(--obs-surface)", subtle: "var(--obs-surface-subtle)" },
          border: { DEFAULT: "var(--obs-border)", strong: "var(--obs-border-strong)" },
          ink: {
            DEFAULT: "var(--obs-ink)",
            secondary: "var(--obs-ink-secondary)",
            muted: "var(--obs-ink-muted)"
          },
          accent: {
            DEFAULT: "var(--obs-accent)",
            hover: "var(--obs-accent-hover)",
            soft: "var(--obs-accent-soft)",
            ring: "var(--obs-accent-ring)"
          },
          success: { DEFAULT: "var(--obs-success)", bg: "var(--obs-success-bg)", border: "var(--obs-success-border)", ink: "var(--obs-success-ink)" },
          warning: { DEFAULT: "var(--obs-warning)", bg: "var(--obs-warning-bg)", border: "var(--obs-warning-border)", ink: "var(--obs-warning-ink)" },
          danger: { DEFAULT: "var(--obs-danger)", bg: "var(--obs-danger-bg)", border: "var(--obs-danger-border)", ink: "var(--obs-danger-ink)" },
          info: { DEFAULT: "var(--obs-info)", bg: "var(--obs-info-bg)", border: "var(--obs-info-border)", ink: "var(--obs-info-ink)" }
        },
        brand: {
          50:  '#f5f7fb',
          100: '#e9edf6',
          200: '#cfd8ea',
          300: '#a9b8d7',
          400: '#7c93c1',
          500: '#5f78b2',
          600: '#4a5f93',
          700: '#3f517c',
          800: '#344163',
          900: '#28324a'
        }
      }
    },
  },
  plugins: [],
}
