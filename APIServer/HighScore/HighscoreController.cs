/*
    Myna API Server
    Copyright (C) 2020-2023 Niels Stockfleth

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace APIServer.HighScore
{
    [ApiController]
    public class HighScoreController : ControllerBase
    {
        public IConfiguration Configuration { get; }

        public IHighScoreService TetrisService { get; }

        public HighScoreController(IConfiguration configuration, IHighScoreService tetrisService)
        {
            Configuration = configuration;
            TetrisService = tetrisService;
        }

        // --- without authentication

        [HttpGet]
        [Route("api/tetris/highscore")]
        public IActionResult GetTetrisHighScores()
        {
            return new JsonResult(TetrisService.GetHighScores(IHighScoreService.TETRIS));
        }

        [HttpPost]
        [Route("api/tetris/highscore")]
        public IActionResult AddTetrisHighScore([FromBody] HighScore value)
        {
            return new JsonResult(TetrisService.AddHighScore(IHighScoreService.TETRIS, value));
        }

        [HttpGet]
        [Route("api/tstetris/highscore")]
        public IActionResult GetTsTetrisHighScores()
        {
            return new JsonResult(TetrisService.GetHighScores(IHighScoreService.TSTETRIS));
        }

        [HttpPost]
        [Route("api/tstetris/highscore")]
        public IActionResult AddTsTetrisHighScore([FromBody] HighScore value)
        {
            return new JsonResult(TetrisService.AddHighScore(IHighScoreService.TSTETRIS, value));
        }

        [HttpGet]
        [Route("api/arkanoid/highscore")]
        public IActionResult GetArkanoidHighScores()
        {
            return new JsonResult(TetrisService.GetHighScores(IHighScoreService.ARKANOID));
        }

        [HttpPost]
        [Route("api/arkanoid/highscore")]
        public IActionResult AddArkanoidHighScore([FromBody] HighScore value)
        {
            return new JsonResult(TetrisService.AddHighScore(IHighScoreService.ARKANOID, value));
        }

        [HttpGet]
        [Route("api/bomb-runner/highscore")]
        public IActionResult GetBombRunnerHighScores()
        {
            return new JsonResult(TetrisService.GetHighScores(IHighScoreService.BOMB_RUNNER));
        }

        [HttpPost]
        [Route("api/bomb-runner/highscore")]
        public IActionResult AddBombRunnerHighScore([FromBody] HighScore value)
        {
            return new JsonResult(TetrisService.AddHighScore(IHighScoreService.BOMB_RUNNER, value));
        }

    }
}
