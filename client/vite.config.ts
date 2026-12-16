import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

// サーバー（ASP.NET Core）の開発用ポート。server/ReportManager.Api/Properties/launchSettings.json と合わせる
const apiServerUrl = "http://localhost:5241";

export default defineConfig({
	plugins: [react()],
	server: {
		proxy: {
			"/api": apiServerUrl,
		},
	},
	build: {
		// 組み立てた画面はサーバーが配るので、サーバーの wwwroot に出す
		outDir: "../server/ReportManager.Api/wwwroot",
		emptyOutDir: true,
	},
});
