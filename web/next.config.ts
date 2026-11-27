import type { NextConfig } from "next";

// The Geçit backend (ASP.NET Core) serves the REST API. The browser talks only to this Next.js origin, so the
// backend's HttpOnly, SameSite=Strict cookies and the X-Gecit-Csrf header keep working unchanged.
const backend = process.env.GECIT_API_URL ?? "http://127.0.0.1:8080";

const nextConfig: NextConfig = {
  output: "standalone",
  poweredByHeader: false,
  async rewrites() {
    return [
      { source: "/api/:path*", destination: `${backend}/api/:path*` },
      { source: "/portal/api/:path*", destination: `${backend}/portal/api/:path*` },
      { source: "/health", destination: `${backend}/health` },
    ];
  },
  async headers() {
    return [{
      source: "/:path*",
      headers: [
        { key: "X-Frame-Options", value: "DENY" },
        { key: "X-Content-Type-Options", value: "nosniff" },
        { key: "Referrer-Policy", value: "same-origin" },
      ],
    }];
  },
};

export default nextConfig;
