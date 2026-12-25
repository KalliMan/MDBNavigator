import { describe, expect, it } from 'vitest'
import {
  dottedPrefix, followsChangedTable, insideCommentOrString, inUsingList, insertTarget, namesProcedure, openBacktickRange, parserText,
  spaceOpensList, tableFromText, tablesInStatement,
} from './mysqlText'

describe('parserText', () => {
  it('keeps a script without DELIMITER as it is', () => {
    const script = "select 'a;b', \"c\\\"d\", `e;f` from t; # x;y\nselect 1 -- z\n/* $$ */"
    expect(parserText(script)).toBe(script)
  })

  it('blanks DELIMITER lines and turns their separator into a semicolon, keeping every position', () => {
    const script = 'DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; END$$\ndelimiter ;\r\nSELECT 2;'
    const text = parserText(script)
    expect(text).toBe('            \nCREATE PROCEDURE p() BEGIN SELECT 1; END; \n           \r\nSELECT 2;')
    expect(text.length).toBe(script.length)
  })

  it('reads the separator as the splitter does', () => {
    expect(parserText('DELIMITER // x\nselect 1//')).toBe('              \nselect 1; ')
    expect(parserText("DELIMITER '$1$'\nselect 1$1$")).toBe('               \nselect 1;  ')
    // Not where a statement has begun, and not in a string or a comment.
    expect(parserText('select 1 delimiter $$')).toBe('select 1 delimiter $$')
    expect(parserText("DELIMITER $$\nselect '$$', `$$` /* $$ */ $$")).toBe("            \nselect '$$', `$$` /* $$ */ ; ")
    // One the splitter refuses changes nothing but its own line.
    expect(parserText('DELIMITER\nselect 1;')).toBe('         \nselect 1;')
    expect(parserText('DELIMITER a\\b\nselect 1;')).toBe('             \nselect 1;')
  })

  it('doesn\'t split an executable comment', () => {
    expect(parserText('DELIMITER $$\n/*!50003 select 1$$ */$$')).toBe('            \n/*!50003 select 1$$ */; ')
  })

  it('makes a character above U+FFFF two underscores', () => {
    // The parser reads nothing of a script with one; MySQL names can't hold one.
    expect(parserText("select '\u{1F600}' from t")).toBe("select '__' from t")
  })

  it('answers again for a new text, and for the same text as before', () => {
    // The last answer is kept (the library and the service ask for the same text one after the other).
    expect(parserText('select `a')).toBe('select  a')
    expect(parserText('select `a')).toBe('select  a')
    expect(parserText('select `a`')).toBe('select `a`')
    expect(parserText('DELIMITER $$\nselect 1$$')).toBe('            \nselect 1; ')
    expect(parserText('select `a')).toBe('select  a')
  })

  it('blanks a backtick that its line doesn\'t close', () => {
    expect(parserText('select * from `fi\nwhere `a` = 1')).toBe('select * from  fi\nwhere `a` = 1')
    expect(parserText('select `a``b`, `c')).toBe('select `a``b`,  c')
  })
})

describe('tablesInStatement', () => {
  it('finds names with their aliases, in backticks too', () => {
    expect(tablesInStatement('select * from film f join `My Table` as `m` straight_join sakila.actor a, `x`.`y` where 1')).toEqual([
      { schema: null, name: 'film', alias: 'f' },
      { schema: null, name: 'My Table', alias: 'm' },
      { schema: 'sakila', name: 'actor', alias: 'a' },
    ])
    expect(tablesInStatement('select * from a, `b c` d')).toEqual([
      { schema: null, name: 'a', alias: null }, { schema: null, name: 'b c', alias: 'd' },
    ])
    expect(tablesInStatement('update low_priority film f set x = 1')).toEqual([{ schema: null, name: 'film', alias: 'f' }])
    expect(tablesInStatement('select * from film where 1')).toEqual([{ schema: null, name: 'film', alias: null }])
    expect(tablesInStatement('select * from film order by 1')).toEqual([{ schema: null, name: 'film', alias: null }])
  })
})

describe('the cursor', () => {
  it('stands after a dot', () => {
    expect(dottedPrefix('select f.')).toEqual(['f'])
    expect(dottedPrefix('select f.ti')).toEqual(['f'])
    expect(dottedPrefix('select `My T`.`a')).toEqual(['My T'])
    expect(dottedPrefix('select sakila.`film`.')).toEqual(['sakila', 'film'])
    expect(dottedPrefix('select 日本.')).toEqual(['日本'])
    expect(dottedPrefix('select ti')).toBeNull()
  })

  it('stands in a backtick name that is still open', () => {
    expect(openBacktickRange('select `fi', 11)).toEqual({ startColumn: 8, endColumn: 11 })
    expect(openBacktickRange('select `fi`', 11)).toEqual({ startColumn: 8, endColumn: 12 })
    expect(openBacktickRange('select `a`.`b', 14)).toEqual({ startColumn: 12, endColumn: 14 })
    expect(openBacktickRange('select `a`', 11)).toBeNull()
    // Asked for at `|`, and My typed before the parser answered: the closing backtick still counts.
    expect(openBacktickRange('select `My`', 9)).toEqual({ startColumn: 8, endColumn: 10 })
    expect(openBacktickRange('select `fi where x', 11)).toEqual({ startColumn: 8, endColumn: 11 })
  })

  it('is where a procedure is named', () => {
    for (const text of ['call ', 'CALL p', 'call sakila.', 'call `sakila`.`fi', 'drop procedure if exists ', 'alter procedure p', 'show create procedure ']) {
      expect(namesProcedure(text), text).toBe(true)
    }
    for (const text of ['call p(', 'select ', 'drop function ']) {
      expect(namesProcedure(text), text).toBe(false)
    }
  })

  it('is in an INSERT\'s columns', () => {
    expect(insertTarget('insert into film (')).toEqual({ schema: null, name: 'film', alias: null })
    expect(insertTarget('insert low_priority ignore into `s`.`My T` (`a b`, c, ')).toEqual({ schema: 's', name: 'My T', alias: null })
    expect(insertTarget('replace film(ti')).toEqual({ schema: null, name: 'film', alias: null })
    expect(insertTarget('insert into film (a) values (')).toBeNull()
    expect(insertTarget('insert into film select ')).toBeNull()
  })

  it('is in the column list of USING', () => {
    for (const text of ['select * from a join b using (', 'select * from a join b using(id', 'select * from a join b USING (id, `x y`, ', 'delete a from a join b using (i']) {
      expect(inUsingList(text), text).toBe(true)
    }
    for (const text of ['select * from a join b using (id) where ', 'update a join b on 1 set ', 'select count(']) {
      expect(inUsingList(text), text).toBe(false)
    }
  })

  it('stands at the alias of a changed table', () => {
    expect(followsChangedTable('delete from film f')).toBe(true)
    expect(followsChangedTable('update `film` f')).toBe(true)
    expect(followsChangedTable('update set x')).toBe(false)
    expect(followsChangedTable('delete quick from film wh')).toBe(true)
  })

  it('opens the list on a space only after a word that introduces a name', () => {
    expect(spaceOpensList('select * from ')).toBe(true)
    expect(spaceOpensList('call ')).toBe(true)
    expect(spaceOpensList('select * from film ')).toBe(false)
    expect(spaceOpensList('select `from` ')).toBe(false)
  })

  it('reads a table the parser reports', () => {
    expect(tableFromText('`sakila`.`My T`', '`m`')).toEqual({ schema: 'sakila', name: 'My T', alias: 'm' })
    expect(tableFromText('film', null)).toEqual({ schema: null, name: 'film', alias: null })
    expect(tableFromText('', null)).toBeNull()
  })
})

describe('insideCommentOrString', () => {
  // Where | stands (at the end when there is none).
  const inside = (source: string) => {
    const at = source.includes('|') ? source.indexOf('|') : source.length
    return insideCommentOrString(source.replace('|', ''), at)
  }

  it('knows a comment, to the end of its line or to where it is closed', () => {
    for (const text of ['select 1 -- rows from ', 'select 1 # f.', 'select 1 -- f.|\nfrom film', 'select 1 /* f.', 'select /* f.| */ 1', 'select 1 --',
      '-- x\n# y|\nselect 1']) {
      expect(inside(text), text).toBe(true)
    }
    // -- only before a blank; a comment in a comment doesn't count twice; /*! … */ is code.
    for (const text of ['select 1 -- x\nfrom ', 'select 1 # x\nfrom ', 'select /* x */ f.', 'select 1 --f.', 'select /* a /* b */ f.',
      'select /*! straight_join */ f.', 'select /*! f.| */ 1', 'select /*M!100100 f.| */ 1', 'select 1 - f.', 'select |/* x */ 1', '']) {
      expect(inside(text), text).toBe(false)
    }
  })

  it('knows a string in either quote, with its backslashes and doubled quotes', () => {
    for (const text of ["where title = 'f.", 'where title = "f.', "select 'it''s f.", String.raw`select 'a\'b f.`, "select 'a|b'", 'select "a""|b"',
      "select 'a' , 'f."]) {
      expect(inside(text), text).toBe(true)
    }
    for (const text of ["where title = 'x' and f.", "select 'it''s' f.", String.raw`select 'a\'b' f.`, String.raw`select 'a\\' f.`, "select |'a'",
      "select 'a'|"]) {
      expect(inside(text), text).toBe(false)
    }
  })

  it('reads what stands in a comment, a string or a name in backticks as text', () => {
    for (const text of ["select 1 -- it's\nfrom f.", "select 1 # it's\nfrom f.", "select /* it's */ f.", "select '-- ' f.", "select '/*' f.",
      "select '#' f.", "select `it's` f.", 'select `a -- b` f.', 'select * from `Fi']) {
      expect(inside(text), text).toBe(false)
    }
  })

  it('answers for the text it is asked with, not the one before', () => {
    expect(inside('select 1 -- f.')).toBe(true)
    expect(inside('select 1 +  f.')).toBe(false)
    expect(inside('select 1 -- f.')).toBe(true)
  })
})
