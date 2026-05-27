(function () {
    "use strict";

    // ===== Configuration =====
    const REFRESH_INTERVAL_MS = 5000;
    const RPC_ENDPOINT = "http://38.154.254.162:8545";
    const DEFAULT_HOURS = 24;
    const LEADERBOARD_TOP = 25;

    // ===== State =====
    let autoRefreshEnabled = true;
    let refreshTimer = null;
    let responseChart = null;
    let selectedHours = DEFAULT_HOURS;
    let expandedTestCaseId = null;
    let currentSortBy = "mean_ms";

    // ===== Utility Functions =====

    function formatDuration(seconds) {
        if (seconds == null || isNaN(seconds)) return "--";
        const s = Math.floor(seconds);
        if (s < 60) return s + "s";
        if (s < 3600) return Math.floor(s / 60) + "m " + (s % 60) + "s";
        const h = Math.floor(s / 3600);
        const m = Math.floor((s % 3600) / 60);
        if (h < 24) return h + "h " + m + "m";
        const d = Math.floor(h / 24);
        return d + "d " + (h % 24) + "h";
    }

    function formatNumber(n, decimals) {
        if (n == null || isNaN(n)) return "--";
        if (decimals !== undefined) return Number(n).toFixed(decimals);
        if (n >= 1e6) return (n / 1e6).toFixed(1) + "M";
        if (n >= 1e3) return (n / 1e3).toFixed(1) + "K";
        return String(n);
    }

    function formatMs(ms) {
        if (ms == null || isNaN(ms)) return "--";
        if (ms >= 1000) return (ms / 1000).toFixed(2) + "s";
        return Number(ms).toFixed(1) + "ms";
    }

    function shortenAddress(addr) {
        if (!addr) return "--";
        if (addr.length <= 12) return addr;
        return addr.slice(0, 6) + "…" + addr.slice(-4);
    }

    function shortenCalldata(data) {
        if (!data) return "--";
        if (data.length <= 18) return data;
        return data.slice(0, 10) + "…" + data.slice(-4);
    }

    function formatTimestamp(ts) {
        if (!ts) return "--";
        try {
            var d = new Date(ts);
            return d.toLocaleTimeString();
        } catch (_) {
            return "--";
        }
    }

    function formatBytes(bytes) {
        if (bytes == null || isNaN(bytes)) return "--";
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024).toFixed(1) + " KB";
        return (bytes / (1024 * 1024)).toFixed(1) + " MB";
    }

    // ===== DOM References =====

    var dom = {
        statusDot: document.getElementById("status-dot"),
        statGenerations: document.getElementById("stat-generations"),
        statTestCases: document.getElementById("stat-test-cases"),
        statUptime: document.getElementById("stat-uptime"),
        statBestTime: document.getElementById("stat-best-time"),
        genNumber: document.getElementById("gen-number"),
        genStatus: document.getElementById("gen-status"),
        genProgressFill: document.getElementById("gen-progress-fill"),
        genProgressText: document.getElementById("gen-progress-text"),
        genBest: document.getElementById("gen-best"),
        genAvg: document.getElementById("gen-avg"),
        genElapsed: document.getElementById("gen-elapsed"),
        leaderboardBody: document.getElementById("leaderboard-body"),
        lastRefresh: document.getElementById("last-refresh"),
        autoRefreshToggle: document.getElementById("auto-refresh-toggle"),
        sortSelect: document.getElementById("sort-select"),
    };

    // ===== API Fetching =====

    function apiFetch(path) {
        return fetch(path).then(function (r) {
            if (!r.ok) throw new Error("HTTP " + r.status);
            return r.json();
        });
    }

    function fetchStats() {
        return apiFetch("/api/stats");
    }

    function fetchLeaderboard() {
        return apiFetch("/api/leaderboard?top=" + LEADERBOARD_TOP + "&sortBy=" + currentSortBy);
    }

    function fetchCurrentGeneration() {
        return apiFetch("/api/generations/current");
    }

    function fetchGenerationHistory(hours) {
        var qs = hours > 0 ? "?last=100" : "?last=1000";
        return apiFetch("/api/generations/history" + qs);
    }

    function fetchTimeseries(hours) {
        var qs = hours > 0 ? "?metric=best&hours=" + hours : "?metric=best&hours=8760";
        return apiFetch("/api/stats/timeseries" + qs);
    }

    function fetchTestCaseDetail(id) {
        return apiFetch("/api/leaderboard/" + encodeURIComponent(id));
    }

    // ===== Update: Stats Ribbon =====

    function updateStats(data) {
        dom.statGenerations.textContent = formatNumber(data.totalGenerations);
        dom.statTestCases.textContent = formatNumber(data.totalTestCases);
        dom.statUptime.textContent = formatDuration(data.uptimeSeconds);
        dom.statBestTime.textContent = formatMs(data.bestFitnessEver);
    }

    function setOnline(online) {
        dom.statusDot.className = "status-dot " + (online ? "status-online" : "status-offline");
        dom.statusDot.title = online ? "Connected" : "Disconnected";
    }

    // ===== Update: Current Generation =====

    function updateCurrentGeneration(data) {
        dom.genNumber.textContent = data.generationNumber != null ? data.generationNumber : "--";
        dom.genStatus.textContent = data.status || "--";

        var total = data.populationSize || 0;
        var evaluated = data.evaluatedCount || 0;
        var pct = total > 0 ? Math.round((evaluated / total) * 100) : 0;
        dom.genProgressFill.style.width = pct + "%";
        dom.genProgressText.textContent = evaluated + " / " + total;

        dom.genBest.textContent = formatMs(data.bestResponseTimeMs);
        dom.genAvg.textContent = formatMs(data.avgResponseTimeMs);
        dom.genElapsed.textContent = formatDuration(data.elapsedSeconds);
    }

    // ===== Chart =====

    function initChart() {
        var ctx = document.getElementById("response-chart").getContext("2d");
        responseChart = new Chart(ctx, {
            type: "line",
            data: {
                datasets: [
                    {
                        label: "Best",
                        borderColor: "#4caf50",
                        backgroundColor: "rgba(76,175,80,0.1)",
                        borderWidth: 2,
                        pointRadius: 2,
                        pointHoverRadius: 4,
                        fill: false,
                        tension: 0.3,
                        data: [],
                    },
                    {
                        label: "Avg",
                        borderColor: "#ff9800",
                        backgroundColor: "rgba(255,152,0,0.1)",
                        borderWidth: 2,
                        pointRadius: 2,
                        pointHoverRadius: 4,
                        fill: false,
                        tension: 0.3,
                        data: [],
                    },
                    {
                        label: "P99",
                        borderColor: "#e94560",
                        backgroundColor: "rgba(233,69,96,0.1)",
                        borderWidth: 2,
                        pointRadius: 2,
                        pointHoverRadius: 4,
                        fill: false,
                        tension: 0.3,
                        data: [],
                    },
                ],
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                interaction: {
                    mode: "index",
                    intersect: false,
                },
                plugins: {
                    legend: {
                        labels: {
                            color: "#a0a0b8",
                            font: { size: 11 },
                        },
                    },
                    tooltip: {
                        backgroundColor: "#16213e",
                        titleColor: "#e0e0e0",
                        bodyColor: "#e0e0e0",
                        borderColor: "#3a3a5a",
                        borderWidth: 1,
                    },
                },
                scales: {
                    x: {
                        type: "linear",
                        title: {
                            display: true,
                            text: "Generation",
                            color: "#6a6a80",
                        },
                        ticks: { color: "#6a6a80" },
                        grid: { color: "rgba(42,42,74,0.5)" },
                    },
                    y: {
                        title: {
                            display: true,
                            text: "Response Time (ms)",
                            color: "#6a6a80",
                        },
                        ticks: { color: "#6a6a80" },
                        grid: { color: "rgba(42,42,74,0.5)" },
                        beginAtZero: false,
                    },
                },
            },
        });
    }

    function updateChart(history) {
        if (!responseChart || !history || !history.length) return;

        var bestData = [];
        var avgData = [];
        var p99Data = [];

        for (var i = 0; i < history.length; i++) {
            var g = history[i];
            var gen = g.generationNumber;
            if (g.bestResponseTimeMs != null)
                bestData.push({ x: gen, y: g.bestResponseTimeMs });
            if (g.avgResponseTimeMs != null)
                avgData.push({ x: gen, y: g.avgResponseTimeMs });
            if (g.p99ResponseTimeMs != null)
                p99Data.push({ x: gen, y: g.p99ResponseTimeMs });
        }

        responseChart.data.datasets[0].data = bestData;
        responseChart.data.datasets[1].data = avgData;
        responseChart.data.datasets[2].data = p99Data;
        responseChart.update("none");
    }

    // ===== Leaderboard =====

    function renderLeaderboard(entries) {
        if (!entries || entries.length === 0) {
            dom.leaderboardBody.innerHTML =
                '<tr><td colspan="11" class="loading-cell">No data yet</td></tr>';
            return;
        }

        var html = "";
        for (var i = 0; i < entries.length; i++) {
            var e = entries[i];
            var rank = e.rankPosition || i + 1;
            var rowClass = "";
            if (rank === 1) rowClass = "rank-1";
            else if (rank === 2) rowClass = "rank-2";
            else if (rank === 3) rowClass = "rank-3";

            var badgeClass = rank <= 3 ? ' rank-badge rank-' + rank : '';

            html += '<tr class="leaderboard-row ' + rowClass + '" data-id="' + escapeAttr(e.testCaseId) + '">';
            html += '<td><span class="' + badgeClass + '">' + rank + "</span></td>";
            html += "<td>" + formatMs(e.meanMs) + "</td>";
            html += "<td>" + formatMs(e.medianMs) + "</td>";
            html += "<td>" + formatMs(e.p99Ms) + "</td>";
            html += "<td>" + formatMs(e.stdDevMs) + "</td>";
            html += "<td>" + (e.stdDevMs != null && e.meanMs ? (e.stdDevMs / e.meanMs * 100).toFixed(1) + "%" : "--") + "</td>";
            html += '<td class="text-cell">' + escapeHtml(shortenAddress(e.toAddress)) + "</td>";
            html += '<td>' + escapeHtml(shortenCalldata(e.calldataPreview)) + "</td>";
            html += "<td>" + formatNumber(e.gasLimit) + "</td>";
            html += "<td>" + (e.generationNumber != null ? e.generationNumber : "--") + "</td>";
            html += "<td>" + (e.timesValidated != null ? e.timesValidated : "--") + "</td>";
            html += "</tr>";

            if (expandedTestCaseId === e.testCaseId) {
                html += '<tr class="detail-row" data-detail-for="' + escapeAttr(e.testCaseId) + '">';
                html += '<td colspan="11"><div class="detail-panel" id="detail-' + escapeAttr(e.testCaseId) + '">Loading details...</div></td></tr>';
            }
        }

        dom.leaderboardBody.innerHTML = html;

        var rows = dom.leaderboardBody.querySelectorAll(".leaderboard-row");
        for (var j = 0; j < rows.length; j++) {
            rows[j].addEventListener("click", onLeaderboardRowClick);
        }

        if (expandedTestCaseId) {
            loadDetailPanel(expandedTestCaseId);
        }
    }

    function escapeHtml(str) {
        if (!str) return "";
        return str.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
    }

    function escapeAttr(str) {
        if (!str) return "";
        return str.replace(/&/g, "&amp;").replace(/"/g, "&quot;");
    }

    function onLeaderboardRowClick(ev) {
        var row = ev.currentTarget;
        var id = row.getAttribute("data-id");

        if (expandedTestCaseId === id) {
            expandedTestCaseId = null;
            var detailRow = dom.leaderboardBody.querySelector('[data-detail-for="' + id + '"]');
            if (detailRow) detailRow.remove();
            return;
        }

        var oldDetail = dom.leaderboardBody.querySelector(".detail-row");
        if (oldDetail) oldDetail.remove();

        expandedTestCaseId = id;

        var newDetailRow = document.createElement("tr");
        newDetailRow.className = "detail-row";
        newDetailRow.setAttribute("data-detail-for", id);
        newDetailRow.innerHTML =
            '<td colspan="11"><div class="detail-panel" id="detail-' + escapeAttr(id) + '">Loading details...</div></td>';
        row.parentNode.insertBefore(newDetailRow, row.nextSibling);

        loadDetailPanel(id);
    }

    function loadDetailPanel(testCaseId) {
        fetchTestCaseDetail(testCaseId)
            .then(function (detail) {
                renderDetailPanel(testCaseId, detail);
            })
            .catch(function () {
                var el = document.getElementById("detail-" + testCaseId);
                if (el) el.textContent = "Failed to load details.";
            });
    }

    function renderDetailPanel(testCaseId, d) {
        var panel = document.getElementById("detail-" + testCaseId);
        if (!panel) return;

        var ethCallParams = {
            from: d.fromAddress || undefined,
            to: d.toAddress || undefined,
            gas: d.gasLimit ? "0x" + Number(d.gasLimit).toString(16) : undefined,
            data: d.calldata || undefined,
            value: d.value || undefined,
        };

        // Remove undefined fields
        var cleanParams = {};
        for (var k in ethCallParams) {
            if (ethCallParams[k] !== undefined) {
                cleanParams[k] = ethCallParams[k];
            }
        }

        var blockTag = d.blockNumber ? "0x" + Number(d.blockNumber).toString(16) : "latest";
        var paramsJson = JSON.stringify(cleanParams, null, 2);

        var curlCmd = buildCurl(cleanParams, blockTag);
        var jsonRpcPayload = buildJsonRpc(cleanParams, blockTag);

        var html = '<div class="detail-grid">';

        // Left: params
        html += '<div class="detail-section">';
        html += "<h3>eth_call Parameters</h3>";
        html += '<pre class="detail-params">' + escapeHtml(paramsJson) + "\n\nBlock: " + escapeHtml(blockTag) + "</pre>";
        if (d.origin) {
            html += '<p style="margin-top:0.5rem;font-size:0.78rem;color:#a0a0b8;">Origin: ' + escapeHtml(d.origin);
            if (d.parentId1) html += " | Parent 1: " + escapeHtml(String(d.parentId1));
            if (d.parentId2) html += " | Parent 2: " + escapeHtml(String(d.parentId2));
            html += "</p>";
        }
        html += "</div>";

        // Right: stats
        html += '<div class="detail-section">';
        html += "<h3>Validation Stats</h3>";
        html += '<div class="detail-stats-grid">';
        html += detailStatHtml("Mean", formatMs(d.meanMs));
        html += detailStatHtml("Median", formatMs(d.medianMs));
        html += detailStatHtml("P99", formatMs(d.p99Ms));
        html += detailStatHtml("Min", formatMs(d.minMs));
        html += detailStatHtml("Max", formatMs(d.maxMs));
        html += detailStatHtml("StdDev", formatMs(d.stdDevMs));
        html += detailStatHtml("CV", d.coefficientOfVariation != null ? (d.coefficientOfVariation * 100).toFixed(1) + "%" : "--");
        html += detailStatHtml("Error Rate", d.errorRate != null ? (d.errorRate * 100).toFixed(1) + "%" : "--");
        html += detailStatHtml("Runs", d.runCount != null ? String(d.runCount) : "--");
        html += detailStatHtml("Generation", d.generationNumber != null ? String(d.generationNumber) : "--");
        html += detailStatHtml("Multicall", d.useMulticall ? "Yes" : "No");
        html += "</div>";
        html += "</div>";

        html += "</div>"; // end detail-grid

        html += '<div class="detail-actions">';
        html += '<button class="copy-btn" data-copy="curl" data-payload="' + escapeAttr(curlCmd) + '">Copy as curl</button>';
        html += '<button class="copy-btn" data-copy="jsonrpc" data-payload="' + escapeAttr(jsonRpcPayload) + '">Copy as JSON-RPC</button>';
        html += "</div>";

        panel.innerHTML = html;

        var copyBtns = panel.querySelectorAll(".copy-btn");
        for (var i = 0; i < copyBtns.length; i++) {
            copyBtns[i].addEventListener("click", onCopyClick);
        }
    }

    function detailStatHtml(label, value) {
        return (
            '<div class="detail-stat"><span class="detail-stat-label">' +
            escapeHtml(label) +
            '</span><span class="detail-stat-value">' +
            escapeHtml(value) +
            "</span></div>"
        );
    }

    function buildCurl(params, blockTag) {
        var rpcBody = {
            jsonrpc: "2.0",
            method: "eth_call",
            params: [params, blockTag],
            id: 1,
        };
        return (
            'curl -s -X POST ' + RPC_ENDPOINT + ' -H "Content-Type: application/json" -d \'' +
            JSON.stringify(rpcBody) +
            "'"
        );
    }

    function buildJsonRpc(params, blockTag) {
        var rpcBody = {
            jsonrpc: "2.0",
            method: "eth_call",
            params: [params, blockTag],
            id: 1,
        };
        return JSON.stringify(rpcBody, null, 2);
    }

    function onCopyClick(ev) {
        ev.stopPropagation();
        var btn = ev.currentTarget;
        var payload = btn.getAttribute("data-payload");
        navigator.clipboard.writeText(payload).then(function () {
            btn.classList.add("copied");
            var origText = btn.textContent;
            btn.textContent = "Copied!";
            setTimeout(function () {
                btn.classList.remove("copied");
                btn.textContent = origText;
            }, 1500);
        });
    }

    // ===== Main Refresh =====

    function refresh() {
        Promise.all([
            fetchStats(),
            fetchLeaderboard(),
            fetchCurrentGeneration(),
            fetchGenerationHistory(selectedHours),
        ])
            .then(function (results) {
                var stats = results[0];
                var leaderboard = results[1];
                var currentGen = results[2];
                var history = results[3];

                setOnline(true);
                updateStats(stats);
                renderLeaderboard(leaderboard);
                updateCurrentGeneration(currentGen);
                updateChart(history);
                dom.lastRefresh.textContent = new Date().toLocaleTimeString();
            })
            .catch(function (err) {
                console.error("Refresh failed:", err);
                setOnline(false);
            });
    }

    // ===== Auto-Refresh =====

    function startAutoRefresh() {
        stopAutoRefresh();
        refreshTimer = setInterval(refresh, REFRESH_INTERVAL_MS);
    }

    function stopAutoRefresh() {
        if (refreshTimer) {
            clearInterval(refreshTimer);
            refreshTimer = null;
        }
    }

    function onAutoRefreshToggle() {
        autoRefreshEnabled = dom.autoRefreshToggle.checked;
        if (autoRefreshEnabled) {
            startAutoRefresh();
        } else {
            stopAutoRefresh();
        }
    }

    // ===== Range Buttons =====

    function onRangeButtonClick(ev) {
        var btn = ev.currentTarget;
        var hours = parseInt(btn.getAttribute("data-hours"), 10);
        selectedHours = hours;

        var allBtns = document.querySelectorAll(".range-btn");
        for (var i = 0; i < allBtns.length; i++) {
            allBtns[i].classList.remove("active");
        }
        btn.classList.add("active");

        fetchGenerationHistory(hours)
            .then(function (history) {
                updateChart(history);
            })
            .catch(function (err) {
                console.error("Failed to fetch history:", err);
            });
    }

    // ===== Sort Select =====

    function onSortChange() {
        currentSortBy = dom.sortSelect.value;
        expandedTestCaseId = null;
        fetchLeaderboard()
            .then(function (entries) {
                renderLeaderboard(entries);
            })
            .catch(function (err) {
                console.error("Failed to fetch leaderboard:", err);
            });
    }

    // ===== Init =====

    function init() {
        initChart();

        dom.autoRefreshToggle.addEventListener("change", onAutoRefreshToggle);
        dom.sortSelect.addEventListener("change", onSortChange);

        var rangeBtns = document.querySelectorAll(".range-btn");
        for (var i = 0; i < rangeBtns.length; i++) {
            rangeBtns[i].addEventListener("click", onRangeButtonClick);
        }

        refresh();
        startAutoRefresh();
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", init);
    } else {
        init();
    }
})();
